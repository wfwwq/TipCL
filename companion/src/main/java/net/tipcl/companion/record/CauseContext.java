package net.tipcl.companion.record;

import java.util.ArrayDeque;
import java.util.UUID;
import java.util.concurrent.atomic.AtomicLong;

import net.minecraft.server.level.ServerPlayer;

/**
 * Thread-local cause stack. Every mixin that knows "who is doing this" pushes a
 * frame around the vanilla call; the recorder reads the top frame. An empty
 * stack means {@code natural}.
 */
public final class CauseContext {
    public static final String NATURAL = "natural";
    public static final String PLAYER_BREAK = "player.break";
    public static final String PLAYER_PLACE = "player.place";
    public static final String PLAYER_USE = "player.use";
    public static final String PLAYER_BUCKET = "player.bucket";
    public static final String EXPLOSION = "explosion";
    public static final String COMMAND = "command";
    public static final String ROLLBACK = "rollback";

    private static final AtomicLong CONTEXT_IDS = new AtomicLong();

    public record Frame(String cause, UUID player, String playerName, long contextId) {
    }

    private static final Frame NATURAL_FRAME = new Frame(NATURAL, null, null, 0L);

    private static final ThreadLocal<ArrayDeque<Frame>> STACK =
            ThreadLocal.withInitial(ArrayDeque::new);

    private CauseContext() {
    }

    public static void push(String cause, ServerPlayer player) {
        push(cause,
                player == null ? null : player.getUUID(),
                player == null ? null : player.getGameProfile().getName());
    }

    public static void push(String cause, UUID player, String playerName) {
        STACK.get().push(new Frame(cause, player, playerName, CONTEXT_IDS.incrementAndGet()));
    }

    public static void pop() {
        ArrayDeque<Frame> stack = STACK.get();
        if (!stack.isEmpty()) {
            stack.pop();
        }
        if (stack.isEmpty()) {
            STACK.remove();
        }
    }

    public static Frame current() {
        Frame frame = STACK.get().peek();
        return frame == null ? NATURAL_FRAME : frame;
    }

    public static boolean hasContext() {
        return !STACK.get().isEmpty();
    }

    /** Used by the recorder when it has to bail out of a half-applied call. */
    static void clear() {
        STACK.remove();
    }
}
