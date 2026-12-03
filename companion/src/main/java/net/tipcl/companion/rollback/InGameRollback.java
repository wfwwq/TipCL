package net.tipcl.companion.rollback;

import java.util.ArrayDeque;
import java.util.ArrayList;
import java.util.Arrays;
import java.util.Deque;
import java.util.HashMap;
import java.util.List;
import java.util.Map;
import java.util.UUID;

import net.minecraft.core.BlockPos;
import net.minecraft.core.registries.Registries;
import net.minecraft.nbt.CompoundTag;
import net.minecraft.network.chat.Component;
import net.minecraft.resources.ResourceKey;
import net.minecraft.resources.ResourceLocation;
import net.minecraft.server.MinecraftServer;
import net.minecraft.server.level.ServerLevel;
import net.minecraft.server.level.ServerPlayer;
import net.minecraft.server.level.TicketType;
import net.minecraft.world.level.ChunkPos;
import net.minecraft.world.level.Level;
import net.minecraft.world.level.block.Block;
import net.minecraft.world.level.block.entity.BlockEntity;
import net.minecraft.world.level.block.state.BlockState;

import net.tipcl.companion.Companion;
import net.tipcl.companion.CompanionConfig;
import net.tipcl.companion.journal.NbtCodec;
import net.tipcl.companion.record.CauseContext;
import net.tipcl.companion.record.Recorder;

/**
 * Plans and executes in-game undo/redo. The plan is a three-way comparison
 * (current / before / after), writes are batched per tick and every write runs
 * inside a {@code rollback} cause frame so it lands in the journal and can be
 * subtracted again.
 */
public final class InGameRollback {
    /** Client updates, no neighbour shape updates, no drops. */
    private static final int ROLLBACK_FLAGS = Block.UPDATE_CLIENTS
            | Block.UPDATE_KNOWN_SHAPE
            | Block.UPDATE_SUPPRESS_DROPS;
    private static final int MAX_REDO = 16;

    public static final class Result {
        public final boolean ok;
        public final boolean needsConfirm;
        public final String message;
        public final int planned;
        public final int conflicts;
        public final int already;

        private Result(boolean ok, boolean needsConfirm, String message,
                       int planned, int conflicts, int already) {
            this.ok = ok;
            this.needsConfirm = needsConfirm;
            this.message = message;
            this.planned = planned;
            this.conflicts = conflicts;
            this.already = already;
        }

        static Result failure(String message) {
            return new Result(false, false, message, 0, 0, 0);
        }
    }

    private record Write(String dimension, BlockPos pos, BlockState targetStateValue,
                         byte[] targetNbt, BlockState expectedState) {
    }

    private static final class RedoEntry {
        final String opId;
        final UUID actor;
        final List<Write> writes;
        final Segmenter.Op op;

        RedoEntry(String opId, UUID actor, List<Write> writes, Segmenter.Op op) {
            this.opId = opId;
            this.actor = actor;
            this.writes = writes;
            this.op = op;
        }
    }

    private static final class Job {
        final String kind;
        final Segmenter.Op op;
        final ServerPlayer actor;
        final boolean force;
        final List<Write> writes;
        final List<Write> inverse = new ArrayList<>();
        final Map<ChunkPos, String> tickets = new HashMap<>();
        final String rollbackId;
        int index;
        int applied;
        int conflicts;
        int already;
        int skipped;

        Job(String kind, Segmenter.Op op, ServerPlayer actor, boolean force,
            List<Write> writes, String rollbackId) {
            this.kind = kind;
            this.op = op;
            this.actor = actor;
            this.force = force;
            this.writes = writes;
            this.rollbackId = rollbackId;
        }
    }

    private static final Deque<RedoEntry> REDO = new ArrayDeque<>();
    private static Job job;
    private static int rollbackCounter;
    private static MinecraftServer server;

    private InGameRollback() {
    }

    public static void init(MinecraftServer minecraftServer) {
        server = minecraftServer;
        job = null;
        REDO.clear();
        rollbackCounter = 0;
    }

    public static void cancelAll() {
        Job current = job;
        if (current != null) {
            releaseTickets(current);
        }
        job = null;
        REDO.clear();
    }

    public static boolean isBusy() {
        return job != null;
    }

    public static UUID lastRedoActor() {
        RedoEntry entry = REDO.peek();
        return entry == null ? null : entry.actor;
    }

    public static boolean hasRedo() {
        return !REDO.isEmpty();
    }

    public static Result startUndo(ServerPlayer actor, Segmenter.Op op, boolean force, boolean confirmed) {
        if (job != null) {
            return Result.failure("另一个回滚任务正在进行，请稍后再试");
        }
        if (op == null || op.changes.isEmpty()) {
            return Result.failure("这个操作没有可撤销的方块记录");
        }
        CompanionConfig config = Companion.config();
        if (config == null || !config.ingame.enabled) {
            return Result.failure("游戏内回滚已在 companion.json 中关闭");
        }
        MinecraftServer currentServer = server;
        if (currentServer == null) {
            return Result.failure("服务器尚未就绪");
        }

        Plan plan = buildPlan(currentServer, op, force);
        if (plan.writes.isEmpty()) {
            return Result.failure("没有需要撤回的方块（已有 "
                    + plan.already + " 块是最新状态，跳过冲突 " + plan.conflicts + " 块）");
        }
        if (plan.writes.size() > config.ingame.confirmAbove && !confirmed) {
            return new Result(false, true,
                    "操作 " + op.id + " 需要写回 " + plan.writes.size() + " 个方块，超过确认阈值 "
                            + config.ingame.confirmAbove + "；再执行一次并加上 confirm 参数以确认",
                    plan.writes.size(), plan.conflicts, plan.already);
        }

        String rollbackId = "rb-" + (++rollbackCounter);
        Job newJob = new Job("undo", op, actor, force, plan.writes, rollbackId);
        job = newJob;
        Recorder.recordRollback(rollbackId, List.of(op.id));
        return new Result(true, false,
                "开始撤销 " + op.id + "（" + plan.writes.size() + " 块"
                        + (plan.conflicts > 0 ? "，跳过冲突 " + plan.conflicts + " 块" : "") + "）",
                plan.writes.size(), plan.conflicts, plan.already);
    }

    public static Result startRedo(ServerPlayer actor, boolean confirmed) {
        if (job != null) {
            return Result.failure("另一个回滚任务正在进行，请稍后再试");
        }
        RedoEntry entry = REDO.peek();
        if (entry == null) {
            return Result.failure("没有可以重做的撤销");
        }
        CompanionConfig config = Companion.config();
        if (config == null || !config.ingame.enabled) {
            return Result.failure("游戏内回滚已在 companion.json 中关闭");
        }
        if (entry.writes.size() > config.ingame.confirmAbove && !confirmed) {
            return new Result(false, true,
                    "重做 " + entry.opId + " 需要写回 " + entry.writes.size() + " 个方块，超过确认阈值 "
                            + config.ingame.confirmAbove + "；再执行一次并加上 confirm 参数以确认",
                    entry.writes.size(), 0, 0);
        }
        REDO.pop();
        Job newJob = new Job("redo", entry.op, actor, false, entry.writes,
                "rb-" + (++rollbackCounter));
        job = newJob;
        Recorder.recordRollback(newJob.rollbackId, List.of(entry.opId));
        return new Result(true, false, "开始重做 " + entry.opId + "（" + entry.writes.size() + " 块）",
                entry.writes.size(), 0, 0);
    }

    private record Plan(List<Write> writes, int conflicts, int already) {
    }

    private static Plan buildPlan(MinecraftServer currentServer, Segmenter.Op op,
                                  boolean force) {
        List<Write> writes = new ArrayList<>();
        int conflicts = 0;
        int already = 0;
        for (Segmenter.Change change : op.changes) {
            ServerLevel level = levelOf(currentServer, change.dimension());
            if (level == null) {
                conflicts++;
                continue;
            }
            BlockState current = level.getBlockState(change.pos());
            BlockState target = change.fromState();
            byte[] targetNbt = change.fromNbt();

            if (change.fromState() == change.toState()) {
                byte[] currentNbt = currentNbt(level, change.pos());
                if (targetNbt == null || Arrays.equals(currentNbt, targetNbt)) {
                    already++;
                    continue;
                }
                if (current != change.toState() && !force) {
                    conflicts++;
                    continue;
                }
                writes.add(new Write(change.dimension(), change.pos(), target, targetNbt, current));
                continue;
            }

            if (current == target && Arrays.equals(currentNbt(level, change.pos()), targetNbt)) {
                already++;
                Companion.LOGGER.debug("TipCL rollback plan already-done at {} current={} target={}",
                        change.pos(), Recorder.canonical(current), Recorder.canonical(target));
                continue;
            }
            BlockState expectedState = change.toState();
            if (current == expectedState || force) {
                writes.add(new Write(change.dimension(), change.pos(), target, targetNbt, expectedState));
            } else {
                conflicts++;
            }
        }
        return new Plan(writes, conflicts, already);
    }

    public static void onServerTick(MinecraftServer currentServer) {
        Job current = job;
        if (current == null) {
            return;
        }
        server = currentServer;
        CompanionConfig config = Companion.config();
        int budget = config == null ? 4096 : config.ingame.blocksPerTick;

        CauseContext.push(CauseContext.ROLLBACK, current.actor);
        try {
            while (budget-- > 0 && current.index < current.writes.size()) {
                Write write = current.writes.get(current.index++);
                try {
                    apply(currentServer, current, write);
                } catch (Throwable t) {
                    current.skipped++;
                    Companion.LOGGER.warn("TipCL rollback block write failed at {}", write.pos(), t);
                }
            }
        } catch (Throwable t) {
            Companion.fail(t);
        } finally {
            CauseContext.pop();
        }

        if (current.index >= current.writes.size()) {
            finish(currentServer, current);
        }
    }

    private static void apply(MinecraftServer currentServer, Job current, Write write) {
        ServerLevel level = levelOf(currentServer, write.dimension());
        if (level == null) {
            current.skipped++;
            return;
        }
        ChunkPos chunkPos = new ChunkPos(write.pos());
        level.getChunk(chunkPos.x, chunkPos.z);
        if (current.tickets.putIfAbsent(chunkPos, write.dimension()) == null) {
            level.getChunkSource().addRegionTicket(TicketType.FORCED, chunkPos, 1, chunkPos);
        }

        BlockState actual = level.getBlockState(write.pos());
        if (actual != write.expectedState()) {
            current.conflicts++;
            Companion.LOGGER.debug("TipCL rollback conflict at {} actual={} expected={} target={}",
                    write.pos(), Recorder.canonical(actual),
                    write.expectedState() == null ? "null" : Recorder.canonical(write.expectedState()),
                    write.targetStateValue() == null ? "null" : Recorder.canonical(write.targetStateValue()));
            return;
        }
        byte[] beforeNbt = currentNbt(level, write.pos());
        boolean stateChanged = actual != write.targetStateValue();
        if (!stateChanged && write.targetNbt() == null) {
            current.already++;
            return;
        }
        if (stateChanged && !level.setBlock(write.pos(), write.targetStateValue(), ROLLBACK_FLAGS)) {
            current.skipped++;
            return;
        }
        if (write.targetNbt() != null) {
            restoreBlockEntity(level, current, write);
        }
        current.inverse.add(new Write(write.dimension(), write.pos().immutable(),
                actual, beforeNbt, write.targetStateValue()));
        current.applied++;
    }

    private static void restoreBlockEntity(ServerLevel level, Job current, Write write) {
        try {
            CompoundTag tag = NbtCodec.fromBytes(write.targetNbt());
            BlockEntity blockEntity = level.getBlockEntity(write.pos());
            if (blockEntity == null) {
                current.skipped++;
                return;
            }
            byte[] fresh = currentNbt(level, write.pos());
            Recorder.withBlockEntityTrackingSuppressed(() -> {
                blockEntity.loadWithComponents(tag, level.registryAccess());
                blockEntity.setChanged();
            });
            Recorder.recordBeRestore(level, write.pos(), fresh, write.targetNbt(), current.actor);
        } catch (Throwable t) {
            current.skipped++;
            Companion.LOGGER.warn("TipCL rollback block entity restore failed at {}", write.pos(), t);
        }
    }

    private static void finish(MinecraftServer currentServer, Job current) {
        releaseTickets(current);
        if (current.kind.equals("undo")) {
            if (current.op != null) {
                current.op.undone = true;
            }
            if (!current.inverse.isEmpty() && current.op != null) {
                REDO.push(new RedoEntry(current.op.id,
                        current.actor == null ? null : current.actor.getUUID(),
                        new ArrayList<>(current.inverse), current.op));
                while (REDO.size() > MAX_REDO) {
                    REDO.removeLast();
                }
            }
        } else if (current.op != null) {
            current.op.undone = false;
        }
        String message = (current.kind.equals("undo") ? "撤销完成" : "重做完成")
                + "：写回 " + current.applied + " 块"
                + (current.conflicts > 0 ? "，跳过冲突 " + current.conflicts + " 块" : "")
                + (current.skipped > 0 ? "，失败 " + current.skipped + " 块" : "")
                + (current.already > 0 ? "，已是最新 " + current.already + " 块" : "");
        if (current.actor != null) {
            try {
                current.actor.sendSystemMessage(Component.literal("[TipCL] " + message));
            } catch (Throwable ignored) {
                // player may be gone
            }
        }
        Companion.LOGGER.info("TipCL {} {}: applied={} conflicts={} skipped={} already={}",
                current.kind, current.rollbackId, current.applied, current.conflicts,
                current.skipped, current.already);
        job = null;
    }

    private static void releaseTickets(Job current) {
        MinecraftServer currentServer = server;
        if (currentServer == null) {
            current.tickets.clear();
            return;
        }
        for (Map.Entry<ChunkPos, String> ticket : current.tickets.entrySet()) {
            ServerLevel level = levelOf(currentServer, ticket.getValue());
            if (level != null) {
                level.getChunkSource().removeRegionTicket(TicketType.FORCED, ticket.getKey(), 1, ticket.getKey());
            }
        }
        current.tickets.clear();
    }

    private static ServerLevel levelOf(MinecraftServer currentServer, String dimension) {
        try {
            ResourceKey<Level> key = ResourceKey.create(Registries.DIMENSION,
                    ResourceLocation.parse(dimension));
            return currentServer.getLevel(key);
        } catch (Throwable ignored) {
            return null;
        }
    }

    private static byte[] currentNbt(ServerLevel level, BlockPos pos) {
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
}
