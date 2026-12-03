package net.tipcl.companion.record;

import java.util.ArrayDeque;
import java.util.ArrayList;
import java.util.Arrays;
import java.util.Comparator;
import java.util.List;
import java.util.Map;
import java.util.UUID;
import java.util.concurrent.ConcurrentHashMap;
import java.util.concurrent.atomic.AtomicLong;

import com.google.gson.JsonObject;

import net.minecraft.core.BlockPos;
import net.minecraft.core.registries.BuiltInRegistries;
import net.minecraft.resources.ResourceLocation;
import net.minecraft.server.level.ServerLevel;
import net.minecraft.server.level.ServerPlayer;
import net.minecraft.world.level.Level;
import net.minecraft.world.level.block.entity.BlockEntity;
import net.minecraft.world.level.block.state.BlockState;
import net.minecraft.world.level.block.state.properties.Property;

import net.tipcl.companion.Companion;
import net.tipcl.companion.CompanionConfig;
import net.tipcl.companion.journal.JournalWriter;
import net.tipcl.companion.journal.NbtCodec;
import net.tipcl.companion.journal.Records;
import net.tipcl.companion.rollback.Segmenter;

/**
 * The single recording point. Both the {@code Level.setBlock} mixin and the
 * {@code LevelChunk.setBlockState} fallback call into here; a thread-local
 * depth/capture stack both handles recursive setBlock calls and prevents the
 * chunk-level hook from double recording.
 */
public final class Recorder {
    private static final Map<BlockState, String> CANONICAL_CACHE = new ConcurrentHashMap<>();

    private static volatile JournalWriter journal;
    private static volatile CompanionConfig config;
    private static volatile StringTable strings;
    private static volatile PlayerTable players;
    private static volatile boolean disabled;

    private static final AtomicLong NATURAL_COUNT = new AtomicLong();

    private static final ThreadLocal<Integer> DEPTH = ThreadLocal.withInitial(() -> 0);
    private static final ThreadLocal<ArrayDeque<Capture>> CAPTURES =
            ThreadLocal.withInitial(ArrayDeque::new);
    private static final ThreadLocal<ArrayList<Pending>> PENDING =
            ThreadLocal.withInitial(ArrayList::new);
    private static final ThreadLocal<Integer> BE_SUPPRESS = ThreadLocal.withInitial(() -> 0);

    private record Pending(long q, JournalWriter.Entry entry) {
    }

    private static final class Capture {
        final ServerLevel level;
        final BlockPos pos;
        final BlockState oldState;
        final byte[] oldNbt;
        final CauseContext.Frame frame;
        final long ts;
        final int tick;
        final long q;

        Capture(ServerLevel level, BlockPos pos, BlockState oldState, byte[] oldNbt,
                CauseContext.Frame frame, long ts, int tick, long q) {
            this.level = level;
            this.pos = pos;
            this.oldState = oldState;
            this.oldNbt = oldNbt;
            this.frame = frame;
            this.ts = ts;
            this.tick = tick;
            this.q = q;
        }
    }

    private Recorder() {
    }

    public static void init(JournalWriter writer, CompanionConfig cfg) {
        journal = writer;
        config = cfg;
        strings = new StringTable(writer);
        players = new PlayerTable(writer);
        writer.attachTables(strings, players);
        disabled = false;
        NATURAL_COUNT.set(0L);
        Segmenter.reset();
    }

    public static void disable() {
        disabled = true;
        DEPTH.remove();
        CAPTURES.remove();
        PENDING.remove();
        BE_SUPPRESS.remove();
        NATURAL_COUNT.set(0L);
    }

    public static boolean isRecording() {
        return journal != null && !disabled && config != null && config.enabled;
    }

    public static boolean isBlockEntityTrackingSuppressed() {
        return BE_SUPPRESS.get() > 0;
    }

    public static void withBlockEntityTrackingSuppressed(Runnable action) {
        int depth = BE_SUPPRESS.get();
        BE_SUPPRESS.set(depth + 1);
        try {
            action.run();
        } finally {
            if (depth == 0) {
                BE_SUPPRESS.remove();
            } else {
                BE_SUPPRESS.set(depth);
            }
        }
    }

    // ------------------------------------------------------------------
    // Level.setBlock
    // ------------------------------------------------------------------

    public static void beforeSetBlock(Level level, BlockPos pos) {
        if (!isRecording() || !(level instanceof ServerLevel serverLevel)) {
            return;
        }
        try {
            int depth = DEPTH.get();
            DEPTH.set(depth + 1);
            BlockState oldState = serverLevel.getBlockState(pos);
            byte[] oldNbt = readNbt(serverLevel, pos);
            Capture capture = new Capture(serverLevel, pos.immutable(), oldState, oldNbt,
                    CauseContext.current(), System.currentTimeMillis(), Companion.serverTick(),
                    journal.nextQ());
            CAPTURES.get().push(capture);
        } catch (Throwable t) {
            resetThreadState();
            Companion.fail(t);
        }
    }

    public static void afterSetBlock(Level level, BlockPos pos, boolean changed) {
        if (journal == null || disabled || !(level instanceof ServerLevel serverLevel)) {
            return;
        }
        try {
            Capture capture = CAPTURES.get().poll();
            int depth = Math.max(0, DEPTH.get() - 1);
            DEPTH.set(depth);
            if (capture != null) {
                if (changed) {
                    processSetBlock(capture, serverLevel);
                }
                if (depth == 0) {
                    flushPending();
                }
            }
        } catch (Throwable t) {
            resetThreadState();
            Companion.fail(t);
        }
    }

    /** Fallback recording point for writes that go straight to the chunk. */
    public static void beforeChunkSetBlock(Level level, BlockPos pos) {
        if (!isRecording() || !(level instanceof ServerLevel serverLevel)) {
            return;
        }
        if (DEPTH.get() > 0) {
            return;
        }
        try {
            DEPTH.set(1);
            Capture capture = new Capture(serverLevel, pos.immutable(), serverLevel.getBlockState(pos),
                    readNbt(serverLevel, pos), CauseContext.current(), System.currentTimeMillis(),
                    Companion.serverTick(), journal.nextQ());
            CAPTURES.get().push(capture);
        } catch (Throwable t) {
            resetThreadState();
            Companion.fail(t);
        }
    }

    public static void afterChunkSetBlock(Level level, BlockPos pos, BlockState previous, BlockState current) {
        if (journal == null || disabled || !(level instanceof ServerLevel serverLevel)) {
            return;
        }
        if (DEPTH.get() == 0) {
            return;
        }
        try {
            Capture capture = CAPTURES.get().poll();
            DEPTH.set(0);
            if (capture != null && previous != null && previous != current) {
                processSetBlock(capture, serverLevel);
            }
            flushPending();
        } catch (Throwable t) {
            resetThreadState();
            Companion.fail(t);
        }
    }

    private static void processSetBlock(Capture capture, ServerLevel level) {
        BlockPos pos = capture.pos;
        BlockState newState = level.getBlockState(pos);
        byte[] newNbt = readNbt(level, pos);
        CauseContext.Frame frame = capture.frame;
        String cause = frame.cause();
        boolean natural = CauseContext.NATURAL.equals(cause);
        boolean stateChanged = newState != capture.oldState;
        boolean beChanged = !Arrays.equals(capture.oldNbt, newNbt)
                && (capture.oldNbt != null || newNbt != null);

        if (stateChanged || beChanged) {
            if (natural && !config.recordNatural) {
                NATURAL_COUNT.incrementAndGet();
            } else {
                String dimension = level.dimension().location().toString();
                int dim = strings.internDimension(dimension);
                int causeId = strings.intern(cause);
                Integer playerId = playerIndex(frame);

                if (stateChanged) {
                    int from = strings.intern(canonical(capture.oldState));
                    int to = strings.intern(canonical(newState));
                    JsonObject record = Records.block(capture.q, capture.ts, capture.tick, dim,
                            pos.getX(), pos.getY(), pos.getZ(), from, to, causeId, playerId);
                    addPending(capture.q, new JournalWriter.Entry(Records.toJson(record), "blk",
                            capture.ts, cause));
                }
                if (beChanged) {
                    long q = journal.nextQ();
                    JsonObject record = Records.blockEntity(q, capture.ts, capture.tick, dim,
                            pos.getX(), pos.getY(), pos.getZ(), capture.oldNbt, newNbt,
                            causeId, playerId);
                    addPending(q, new JournalWriter.Entry(Records.toJson(record), "be",
                            capture.ts, cause));
                }
                if (!CauseContext.ROLLBACK.equals(cause)) {
                    Segmenter.onChange(new Segmenter.Change(dimension, pos,
                            capture.oldState, stateChanged ? newState : capture.oldState,
                            capture.oldNbt, newNbt, capture.ts, capture.tick, cause,
                            frame.player(), frame.playerName(), frame.contextId()));
                }
            }
        }
        // Keep the baseline current even for natural/unrecorded changes.
        BlockEntityTracker.setBaseline(level, pos, newNbt);
    }

    // ------------------------------------------------------------------
    // Block entities (setChanged without a block change)
    // ------------------------------------------------------------------

    public static void onLevelTickEnd(ServerLevel level) {
        if (!isRecording()) {
            return;
        }
        try {
            Map<BlockPos, CauseContext.Frame> dirty = BlockEntityTracker.drainDirty(level);
            if (dirty.isEmpty()) {
                return;
            }
            long now = System.currentTimeMillis();
            int tick = Companion.serverTick();
            for (Map.Entry<BlockPos, CauseContext.Frame> entry : dirty.entrySet()) {
                BlockPos pos = entry.getKey();
                CauseContext.Frame frame = entry.getValue();
                byte[] current = readNbt(level, pos);
                byte[] baseline = BlockEntityTracker.baseline(level, pos);
                if (current == null) {
                    BlockEntityTracker.setBaseline(level, pos, null);
                    continue;
                }
                if (baseline == null) {
                    BlockEntityTracker.setBaseline(level, pos, current);
                    continue;
                }
                if (Arrays.equals(baseline, current)) {
                    continue;
                }
                String cause = frame.cause();
                boolean natural = CauseContext.NATURAL.equals(cause);
                if (natural && !config.recordNatural) {
                    NATURAL_COUNT.incrementAndGet();
                    BlockEntityTracker.setBaseline(level, pos, current);
                    continue;
                }
                String dimension = level.dimension().location().toString();
                int dim = strings.internDimension(dimension);
                int causeId = strings.intern(cause);
                Integer playerId = playerIndex(frame);
                long q = journal.nextQ();
                JsonObject record = Records.blockEntity(q, now, tick, dim,
                        pos.getX(), pos.getY(), pos.getZ(), baseline, current, causeId, playerId);
                journal.submit(record, "be", now, cause);
                BlockState state = level.getBlockState(pos);
                if (!CauseContext.ROLLBACK.equals(cause)) {
                    Segmenter.onChange(new Segmenter.Change(dimension, pos, state, state,
                            baseline, current, now, tick, cause, frame.player(),
                            frame.playerName(), frame.contextId()));
                }
                BlockEntityTracker.setBaseline(level, pos, current);
            }
        } catch (Throwable t) {
            Companion.fail(t);
        }
    }

    // ------------------------------------------------------------------
    // Explicit records (rollback bookkeeping)
    // ------------------------------------------------------------------

    public static void recordRollback(String rollbackId, List<String> ops) {
        if (!isRecording()) {
            return;
        }
        long now = System.currentTimeMillis();
        long q = journal.nextQ();
        journal.submit(Records.rollback(q, now, rollbackId, ops), "rb", now, CauseContext.ROLLBACK);
    }

    public static void recordBeRestore(ServerLevel level, BlockPos pos, byte[] from, byte[] to,
                                       ServerPlayer actor) {
        if (!isRecording()) {
            return;
        }
        try {
            long now = System.currentTimeMillis();
            int dim = strings.internDimension(level.dimension().location().toString());
            int cause = strings.intern(CauseContext.ROLLBACK);
            Integer player = actor == null ? null : players.intern(actor.getUUID(),
                    actor.getGameProfile().getName());
            long q = journal.nextQ();
            journal.submit(Records.blockEntity(q, now, Companion.serverTick(), dim,
                    pos.getX(), pos.getY(), pos.getZ(), from, to, cause, player),
                    "be", now, CauseContext.ROLLBACK);
            BlockEntityTracker.setBaseline(level, pos, to);
        } catch (Throwable t) {
            Companion.fail(t);
        }
    }

    public static void flushNatural(int tick) {
        long count = NATURAL_COUNT.getAndSet(0L);
        if (count > 0 && journal != null && !disabled) {
            journal.submit(Records.natural(tick, count), "nat", 0L, null);
        }
    }

    public static void onServerTickStart(int tick) {
        // reserved for future per-tick bookkeeping
    }

    // ------------------------------------------------------------------
    // helpers
    // ------------------------------------------------------------------

    private static void addPending(long q, JournalWriter.Entry entry) {
        PENDING.get().add(new Pending(q, entry));
    }

    private static void flushPending() {
        ArrayList<Pending> pending = PENDING.get();
        if (pending.isEmpty()) {
            return;
        }
        pending.sort(Comparator.comparingLong(Pending::q));
        for (Pending item : pending) {
            journal.submit(item.entry);
        }
        pending.clear();
    }

    private static Integer playerIndex(CauseContext.Frame frame) {
        UUID uuid = frame.player();
        if (uuid == null) {
            return null;
        }
        return players.intern(uuid, frame.playerName());
    }

    private static byte[] readNbt(ServerLevel level, BlockPos pos) {
        try {
            BlockEntity blockEntity = level.getBlockEntity(pos);
            if (blockEntity == null) {
                return null;
            }
            return NbtCodec.toBytes(blockEntity.saveWithFullMetadata(level.registryAccess()));
        } catch (Throwable ignored) {
            return null;
        }
    }

    public static String canonical(BlockState state) {
        String cached = CANONICAL_CACHE.get(state);
        if (cached != null) {
            return cached;
        }
        ResourceLocation name = BuiltInRegistries.BLOCK.getKey(state.getBlock());
        StringBuilder builder = new StringBuilder(name.toString());
        Map<Property<?>, Comparable<?>> properties = state.getValues();
        if (!properties.isEmpty()) {
            List<Property<?>> keys = new ArrayList<>(properties.keySet());
            keys.sort(Comparator.comparing(Property::getName));
            builder.append('[');
            for (int i = 0; i < keys.size(); i++) {
                if (i > 0) {
                    builder.append(',');
                }
                Property<?> property = keys.get(i);
                builder.append(property.getName()).append('=').append(propertyValue(property, properties.get(property)));
            }
            builder.append(']');
        }
        String value = builder.toString();
        CANONICAL_CACHE.put(state, value);
        return value;
    }

    @SuppressWarnings({"unchecked", "rawtypes"})
    private static String propertyValue(Property property, Comparable value) {
        return property.getName(value);
    }

    private static void resetThreadState() {
        DEPTH.remove();
        CAPTURES.remove();
        PENDING.remove();
    }
}
