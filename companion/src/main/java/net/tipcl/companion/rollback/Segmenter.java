package net.tipcl.companion.rollback;

import java.util.ArrayList;
import java.util.Comparator;
import java.util.HashMap;
import java.util.List;
import java.util.Map;
import java.util.UUID;

import net.minecraft.core.BlockPos;
import net.minecraft.world.level.block.state.BlockState;

import net.tipcl.companion.record.CauseContext;

/**
 * Simplified in-game segmenter (route B §8.2): time gap, distance and dimension
 * only. Command and explosion changes are grouped per cause invocation; player
 * changes are grouped per player.
 */
public final class Segmenter {
    public record Change(String dimension, BlockPos pos, BlockState fromState, BlockState toState,
                         byte[] fromNbt, byte[] toNbt, long ts, int tick, String cause,
                         UUID player, String playerName, long contextId) {
    }

    public static final class Op {
        public final String id;
        public final String cause;
        public final UUID player;
        public final String playerName;
        public final String dimension;
        public final List<Change> changes = new ArrayList<>();
        public long startTs;
        public long endTs;
        public int minX;
        public int minY;
        public int minZ;
        public int maxX;
        public int maxY;
        public int maxZ;
        public boolean undone;
        public boolean active = true;
        public long contextId;

        Op(String id, String cause, UUID player, String playerName, String dimension, Change first) {
            this.id = id;
            this.cause = cause;
            this.player = player;
            this.playerName = playerName;
            this.dimension = dimension;
            this.contextId = first.contextId();
            this.startTs = first.ts();
            this.endTs = first.ts();
            this.minX = this.maxX = first.pos().getX();
            this.minY = this.maxY = first.pos().getY();
            this.minZ = this.maxZ = first.pos().getZ();
            this.changes.add(first);
        }

        public int blockCount() {
            return changes.size();
        }

        public String bounds() {
            return minX + "," + minY + "," + minZ + " .. " + maxX + "," + maxY + "," + maxZ;
        }
    }

    private static final long OP_GAP_MS = 90_000L;
    private static final int OP_DISTANCE = 24;
    private static final long BURST_GAP_MS = 5_000L;
    private static final long MAX_CHANGES = 400_000L;
    private static final int MAX_OPS = 4_000;

    private static final List<Op> OPS = new ArrayList<>();
    private static final Map<UUID, Op> ACTIVE_PLAYER = new HashMap<>();
    private static final Map<String, Op> ACTIVE_BURST = new HashMap<>();
    private static int nextId;
    private static int changeCount;

    private Segmenter() {
    }

    public static synchronized void reset() {
        OPS.clear();
        ACTIVE_PLAYER.clear();
        ACTIVE_BURST.clear();
        nextId = 0;
        changeCount = 0;
    }

    public static synchronized void onChange(Change change) {
        if (change == null || change.cause() == null) {
            return;
        }
        String cause = change.cause();
        if (cause.startsWith("player.")) {
            if (change.player() == null) {
                return;
            }
            Op active = ACTIVE_PLAYER.get(change.player());
            if (active != null && active.dimension.equals(change.dimension())
                    && change.ts() - active.endTs <= OP_GAP_MS
                    && distanceSquared(active, change.pos()) <= OP_DISTANCE * OP_DISTANCE) {
                extend(active, change);
                return;
            }
            if (active != null) {
                active.active = false;
            }
            Op op = new Op("op-" + (++nextId), cause, change.player(), change.playerName(),
                    change.dimension(), change);
            OPS.add(op);
            ACTIVE_PLAYER.put(change.player(), op);
            changeCount++;
            evict();
            return;
        }
        if (CauseContext.COMMAND.equals(cause) || CauseContext.EXPLOSION.equals(cause)) {
            String key = cause + "|" + change.dimension() + "|" + change.contextId();
            Op active = ACTIVE_BURST.get(key);
            if (active != null && change.ts() - active.endTs <= BURST_GAP_MS) {
                extend(active, change);
                return;
            }
            Op op = new Op("op-" + (++nextId), cause, change.player(), change.playerName(),
                    change.dimension(), change);
            OPS.add(op);
            ACTIVE_BURST.put(key, op);
            changeCount++;
            evict();
        }
    }

    private static void extend(Op op, Change change) {
        op.changes.add(change);
        op.endTs = Math.max(op.endTs, change.ts());
        op.minX = Math.min(op.minX, change.pos().getX());
        op.minY = Math.min(op.minY, change.pos().getY());
        op.minZ = Math.min(op.minZ, change.pos().getZ());
        op.maxX = Math.max(op.maxX, change.pos().getX());
        op.maxY = Math.max(op.maxY, change.pos().getY());
        op.maxZ = Math.max(op.maxZ, change.pos().getZ());
        changeCount++;
    }

    private static void evict() {
        while ((changeCount > MAX_CHANGES || OPS.size() > MAX_OPS) && !OPS.isEmpty()) {
            Op oldest = OPS.remove(0);
            changeCount -= oldest.changes.size();
            ACTIVE_PLAYER.values().removeIf(op -> op == oldest);
            ACTIVE_BURST.values().removeIf(op -> op == oldest);
        }
    }

    private static int distanceSquared(Op op, BlockPos pos) {
        int dx = Math.max(op.minX - pos.getX(), Math.max(0, pos.getX() - op.maxX));
        int dy = Math.max(op.minY - pos.getY(), Math.max(0, pos.getY() - op.maxY));
        int dz = Math.max(op.minZ - pos.getZ(), Math.max(0, pos.getZ() - op.maxZ));
        return dx * dx + dy * dy + dz * dz;
    }

    public static synchronized List<Op> recent(UUID player, int limit) {
        List<Op> result = new ArrayList<>();
        for (Op op : OPS) {
            if (player != null && !player.equals(op.player)) {
                continue;
            }
            if (!op.changes.isEmpty()) {
                result.add(op);
            }
        }
        result.sort(Comparator.comparingLong((Op op) -> op.endTs).reversed());
        if (result.size() > limit) {
            return new ArrayList<>(result.subList(0, limit));
        }
        return result;
    }

    public static synchronized List<Op> all() {
        return new ArrayList<>(OPS);
    }

    public static synchronized Op find(String token) {
        if (token == null || token.isBlank()) {
            return null;
        }
        String normalized = token.trim();
        if (!normalized.startsWith("op-")) {
            normalized = "op-" + normalized;
        }
        for (int i = OPS.size() - 1; i >= 0; i--) {
            Op op = OPS.get(i);
            if (op.id.equals(normalized)) {
                return op;
            }
        }
        return null;
    }

    public static synchronized Op lastFor(UUID player) {
        Op best = null;
        for (Op op : OPS) {
            if (op.undone || op.changes.isEmpty() || op.cause == null || !op.cause.startsWith("player.")) {
                continue;
            }
            if (player != null && !player.equals(op.player)) {
                continue;
            }
            if (best == null || op.endTs > best.endTs) {
                best = op;
            }
        }
        return best;
    }
}
