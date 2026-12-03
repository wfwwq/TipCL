package net.tipcl.companion.rollback;

import java.time.Instant;
import java.time.ZoneId;
import java.time.format.DateTimeFormatter;
import java.util.List;
import java.util.UUID;

import com.mojang.brigadier.CommandDispatcher;
import com.mojang.brigadier.arguments.StringArgumentType;
import com.mojang.brigadier.builder.LiteralArgumentBuilder;
import com.mojang.brigadier.context.CommandContext;

import net.minecraft.ChatFormatting;
import net.minecraft.commands.CommandSourceStack;
import net.minecraft.commands.Commands;
import net.minecraft.network.chat.ClickEvent;
import net.minecraft.network.chat.Component;
import net.minecraft.network.chat.HoverEvent;
import net.minecraft.server.level.ServerPlayer;

import net.tipcl.companion.Companion;
import net.tipcl.companion.CompanionConfig;

/**
 * {@code /tipcl timeline|show|undo|redo}. The in-game view is deliberately
 * simpler than the launcher timeline; it exists so a player can take back what
 * they just did without leaving the world.
 */
public final class TipclCommand {
    private static final DateTimeFormatter TIME =
            DateTimeFormatter.ofPattern("HH:mm:ss").withZone(ZoneId.systemDefault());

    private TipclCommand() {
    }

    public static void register(CommandDispatcher<CommandSourceStack> dispatcher) {
        LiteralArgumentBuilder<CommandSourceStack> root = Commands.literal("tipcl");
        root.then(Commands.literal("timeline")
                .executes(context -> timeline(context, null))
                .then(Commands.argument("player", StringArgumentType.word())
                        .executes(context -> timeline(context, StringArgumentType.getString(context, "player")))));
        root.then(Commands.literal("show")
                .then(Commands.argument("op", StringArgumentType.word())
                        .executes(TipclCommand::show)));
        root.then(Commands.literal("undo")
                .then(Commands.literal("last")
                        .executes(context -> undoLast(context, false))
                        .then(Commands.literal("confirm").executes(context -> undoLast(context, true))))
                .then(Commands.argument("op", StringArgumentType.word())
                        .executes(context -> undoOp(context, false))
                        .then(Commands.literal("confirm").executes(context -> undoOp(context, true)))));
        root.then(Commands.literal("redo")
                .executes(context -> redo(context, false))
                .then(Commands.literal("confirm").executes(context -> redo(context, true))));
        dispatcher.register(root);
    }

    private static int timeline(CommandContext<CommandSourceStack> context, String playerName) {
        CommandSourceStack source = context.getSource();
        if (!enabled(source)) {
            return 0;
        }
        UUID filter = null;
        if (playerName != null) {
            ServerPlayer target = source.getServer().getPlayerList().getPlayerByName(playerName);
            if (target == null) {
                source.sendFailure(Component.literal("[TipCL] 找不到在线玩家 " + playerName));
                return 0;
            }
            filter = target.getUUID();
        }
        List<Segmenter.Op> ops = Segmenter.recent(filter, 10);
        if (ops.isEmpty()) {
            source.sendSuccess(() -> Component.literal("[TipCL] 还没有可显示的操作"), false);
            return 1;
        }
        source.sendSuccess(() -> Component.literal("[TipCL] 最近的操作（点击编号撤销）")
                .withStyle(ChatFormatting.GOLD), false);
        for (Segmenter.Op op : ops) {
            String line = "[" + TIME.format(Instant.ofEpochMilli(op.endTs)) + "] "
                    + op.id + "  " + op.cause
                    + (op.playerName == null ? "" : "  " + op.playerName)
                    + "  " + op.blockCount() + " 块  " + op.bounds()
                    + (op.undone ? "  (已撤销)" : "");
            Component component = Component.literal(line)
                    .withStyle(style -> style
                            .withColor(op.undone ? ChatFormatting.DARK_GRAY : ChatFormatting.GRAY)
                            .withClickEvent(new ClickEvent(ClickEvent.Action.RUN_COMMAND,
                                    "/tipcl show " + op.id))
                            .withHoverEvent(new HoverEvent(HoverEvent.Action.SHOW_TEXT,
                                    Component.literal("查看 " + op.id))));
            source.sendSuccess(() -> component, false);
        }
        return 1;
    }

    private static int show(CommandContext<CommandSourceStack> context) {
        CommandSourceStack source = context.getSource();
        if (!enabled(source)) {
            return 0;
        }
        Segmenter.Op op = Segmenter.find(StringArgumentType.getString(context, "op"));
        if (op == null) {
            source.sendFailure(Component.literal("[TipCL] 找不到该操作"));
            return 0;
        }
        source.sendSuccess(() -> Component.literal("[TipCL] " + op.id + " · " + op.cause
                + (op.playerName == null ? "" : " · " + op.playerName))
                .withStyle(ChatFormatting.GOLD), false);
        source.sendSuccess(() -> Component.literal("时间 " + TIME.format(Instant.ofEpochMilli(op.startTs))
                + " - " + TIME.format(Instant.ofEpochMilli(op.endTs))), false);
        source.sendSuccess(() -> Component.literal("方块 " + op.blockCount()
                + " · 范围 " + op.bounds() + " · 维度 " + op.dimension), false);
        source.sendSuccess(() -> Component.literal("状态 " + (op.undone ? "已撤销" : "可撤销")
                + " · 撤销：/tipcl undo " + op.id), false);
        return 1;
    }

    private static int undoLast(CommandContext<CommandSourceStack> context, boolean confirmed) {
        CommandSourceStack source = context.getSource();
        if (!enabled(source)) {
            return 0;
        }
        ServerPlayer player = source.getPlayer();
        if (player == null) {
            source.sendFailure(Component.literal("[TipCL] 只有玩家能使用 undo last"));
            return 0;
        }
        Segmenter.Op op = Segmenter.lastFor(player.getUUID());
        if (op == null) {
            source.sendFailure(Component.literal("[TipCL] 没有你最近可以撤销的操作"));
            return 0;
        }
        return runUndo(source, op, false, confirmed);
    }

    private static int undoOp(CommandContext<CommandSourceStack> context, boolean confirmed) {
        CommandSourceStack source = context.getSource();
        if (!enabled(source)) {
            return 0;
        }
        Segmenter.Op op = Segmenter.find(StringArgumentType.getString(context, "op"));
        if (op == null) {
            source.sendFailure(Component.literal("[TipCL] 找不到该操作"));
            return 0;
        }
        return runUndo(source, op, false, confirmed);
    }

    private static int runUndo(CommandSourceStack source, Segmenter.Op op, boolean force, boolean confirmed) {
        if (!canUndo(source, op)) {
            return 0;
        }
        ServerPlayer player = source.getPlayer();
        InGameRollback.Result result = InGameRollback.startUndo(player, op, force, confirmed);
        if (result.needsConfirm) {
            source.sendFailure(Component.literal("[TipCL] " + result.message));
            return 0;
        }
        if (!result.ok) {
            source.sendFailure(Component.literal("[TipCL] " + result.message));
            return 0;
        }
        source.sendSuccess(() -> Component.literal("[TipCL] " + result.message), false);
        return 1;
    }

    private static int redo(CommandContext<CommandSourceStack> context, boolean confirmed) {
        CommandSourceStack source = context.getSource();
        if (!enabled(source)) {
            return 0;
        }
        ServerPlayer player = source.getPlayer();
        UUID redoActor = InGameRollback.lastRedoActor();
        boolean self = player != null && redoActor != null && redoActor.equals(player.getUUID());
        CompanionConfig config = Companion.config();
        if (config != null && config.ingame.requireCheats
                && source.getServer().isSingleplayer() && !source.hasPermission(2)) {
            source.sendFailure(Component.literal("[TipCL] 单人游戏需要开启作弊才能使用 /tipcl redo"));
            return 0;
        }
        if (!self && !source.hasPermission(2)) {
            source.sendFailure(Component.literal("[TipCL] 重做别人的撤销需要权限等级 2"));
            return 0;
        }
        InGameRollback.Result result = InGameRollback.startRedo(player, confirmed);
        if (result.needsConfirm) {
            source.sendFailure(Component.literal("[TipCL] " + result.message));
            return 0;
        }
        if (!result.ok) {
            source.sendFailure(Component.literal("[TipCL] " + result.message));
            return 0;
        }
        source.sendSuccess(() -> Component.literal("[TipCL] " + result.message), false);
        return 1;
    }

    private static boolean canUndo(CommandSourceStack source, Segmenter.Op op) {
        CompanionConfig config = Companion.config();
        if (config == null || !config.ingame.enabled) {
            source.sendFailure(Component.literal("[TipCL] 游戏内回滚已在 companion.json 中关闭"));
            return false;
        }
        ServerPlayer player = source.getPlayer();
        boolean self = player != null && op.player != null && op.player.equals(player.getUUID());
        if (config.ingame.requireCheats && source.getServer().isSingleplayer()
                && !source.hasPermission(2)) {
            source.sendFailure(Component.literal("[TipCL] 单人游戏需要开启作弊才能使用 /tipcl undo"));
            return false;
        }
        if (!self && !source.hasPermission(2)) {
            source.sendFailure(Component.literal("[TipCL] 撤销别人的操作需要权限等级 2"));
            return false;
        }
        return true;
    }

    private static boolean enabled(CommandSourceStack source) {
        if (!Companion.ingameCommandsAllowed()) {
            source.sendFailure(Component.literal("[TipCL] 游戏内命令已在 companion.json 中关闭"));
            return false;
        }
        return true;
    }
}
