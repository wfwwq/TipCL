package net.tipcl.companion.record;

import java.util.HashMap;
import java.util.LinkedHashMap;
import java.util.Map;
import java.util.WeakHashMap;

import net.minecraft.nbt.CompoundTag;
import net.minecraft.server.level.ServerLevel;
import net.minecraft.world.level.Level;
import net.minecraft.world.level.block.entity.BlockEntity;
import net.minecraft.world.level.chunk.LevelChunk;
import net.minecraft.core.BlockPos;

import net.tipcl.companion.journal.NbtCodec;

/**
 * Tracks block entities that call {@code setChanged()}. At the end of a world
 * tick the recorder compares the current NBT with the baseline captured when the
 * block entity entered the world; only real differences produce {@code be}
 * records.
 *
 * <p>The baseline cache is capped (32 MiB) so a huge storage-heavy world cannot
 * grow the mod's heap without bound. Once the cap is hit, new block entities are
 * tracked lazily: their first observed state becomes the baseline.</p>
 */
public final class BlockEntityTracker {
    private static final long MAX_BASELINE_BYTES = 32L * 1024L * 1024L;
    private static final int MAX_BASELINES = 200_000;

    private static final Map<ServerLevel, LevelState> STATES = new WeakHashMap<>();

    private static final class LevelState {
        final Map<BlockPos, byte[]> baselines = new HashMap<>();
        final LinkedHashMap<BlockPos, CauseContext.Frame> dirty = new LinkedHashMap<>();
        long baselineBytes;
        boolean capped;
    }

    private BlockEntityTracker() {
    }

    private static LevelState state(ServerLevel level) {
        synchronized (STATES) {
            return STATES.computeIfAbsent(level, ignored -> new LevelState());
        }
    }

    /** Captures the first baseline of a block entity when it is registered. */
    public static void seed(BlockEntity blockEntity) {
        if (!Recorder.isRecording()) {
            return;
        }
        try {
            Level level = blockEntity.getLevel();
            if (!(level instanceof ServerLevel serverLevel)) {
                return;
            }
            LevelState state = state(serverLevel);
            if (state.capped) {
                return;
            }
            CompoundTag tag = blockEntity.saveWithFullMetadata(level.registryAccess());
            byte[] nbt = NbtCodec.toBytes(tag);
            synchronized (state) {
                if (state.capped) {
                    return;
                }
                if (state.baselines.size() >= MAX_BASELINES
                        || state.baselineBytes + nbt.length > MAX_BASELINE_BYTES) {
                    state.capped = true;
                    return;
                }
                setBaselineLocked(state, blockEntity.getBlockPos(), nbt);
            }
        } catch (Throwable ignored) {
            // A block entity that cannot be serialized simply has no baseline.
        }
    }

    public static void markDirty(BlockEntity blockEntity) {
        if (!Recorder.isRecording() || Recorder.isBlockEntityTrackingSuppressed()) {
            return;
        }
        try {
            Level level = blockEntity.getLevel();
            if (!(level instanceof ServerLevel serverLevel)) {
                return;
            }
            LevelState state = state(serverLevel);
            CauseContext.Frame frame = CauseContext.current();
            synchronized (state) {
                state.dirty.putIfAbsent(blockEntity.getBlockPos().immutable(), frame);
            }
        } catch (Throwable ignored) {
            // never let bookkeeping take the game down
        }
    }

    public static Map<BlockPos, CauseContext.Frame> drainDirty(ServerLevel level) {
        LevelState state = state(level);
        synchronized (state) {
            if (state.dirty.isEmpty()) {
                return Map.of();
            }
            Map<BlockPos, CauseContext.Frame> copy = new LinkedHashMap<>(state.dirty);
            state.dirty.clear();
            return copy;
        }
    }

    public static byte[] baseline(ServerLevel level, BlockPos pos) {
        LevelState state = state(level);
        synchronized (state) {
            return state.baselines.get(pos);
        }
    }

    public static void setBaseline(ServerLevel level, BlockPos pos, byte[] nbt) {
        LevelState state = state(level);
        synchronized (state) {
            setBaselineLocked(state, pos, nbt);
        }
    }

    private static void setBaselineLocked(LevelState state, BlockPos pos, byte[] nbt) {
        byte[] previous = nbt == null ? state.baselines.remove(pos) : state.baselines.put(pos.immutable(), nbt);
        if (previous != null) {
            state.baselineBytes -= previous.length;
        }
        if (nbt != null) {
            state.baselineBytes += nbt.length;
        }
        state.baselineBytes = Math.max(0L, state.baselineBytes);
    }

    /** Drops state of a chunk that unloads, so long sessions do not leak. */
    public static void forgetChunk(LevelChunk chunk) {
        try {
            if (!(chunk.getLevel() instanceof ServerLevel serverLevel)) {
                return;
            }
            LevelState state = state(serverLevel);
            synchronized (state) {
                for (BlockPos pos : chunk.getBlockEntities().keySet()) {
                    byte[] removed = state.baselines.remove(pos);
                    if (removed != null) {
                        state.baselineBytes -= removed.length;
                    }
                    state.dirty.remove(pos);
                }
                state.baselineBytes = Math.max(0L, state.baselineBytes);
            }
        } catch (Throwable ignored) {
            // best effort only
        }
    }
}
