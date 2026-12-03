package net.tipcl.companion.gametest;

import java.util.List;

import net.fabricmc.fabric.api.gametest.v1.FabricGameTest;

import net.minecraft.core.BlockPos;
import net.minecraft.core.Direction;
import net.minecraft.gametest.framework.GameTest;
import net.minecraft.gametest.framework.GameTestHelper;
import net.minecraft.server.MinecraftServer;
import net.minecraft.server.level.ServerLevel;
import net.minecraft.server.level.ServerPlayer;
import net.minecraft.world.InteractionHand;
import net.minecraft.world.InteractionResult;
import net.minecraft.world.item.BlockItem;
import net.minecraft.world.item.ItemStack;
import net.minecraft.world.item.Items;
import net.minecraft.world.item.context.BlockPlaceContext;
import net.minecraft.world.level.GameType;
import net.minecraft.world.level.Level;
import net.minecraft.world.level.block.Blocks;
import net.minecraft.world.phys.BlockHitResult;
import net.minecraft.world.phys.Vec3;

import net.tipcl.companion.Companion;
import net.tipcl.companion.record.CauseContext;
import net.tipcl.companion.rollback.InGameRollback;
import net.tipcl.companion.rollback.Segmenter;

/**
 * 路线 B 的 Fabric gametest：在无头专用服务端上跑真实 mod（mixin 生效），
 * 覆盖记录上下文、命令/爆炸来源、容器撤销与 redo 幂等、单人作弊权限分支。
 *
 * <p>每个测试用独立的 batch，避免并行的测试互相看到同一条 journal；断言分两层：
 * 内存里的 {@link Segmenter} 用来验证来源/玩家，{@link JournalProbe} 用来验证
 * 真正写进 NDJSON 的记录。测试结构统一用 fabric-gametest-api-v1 自带的 8³ 空结构，
 * 相对坐标 0..7。</p>
 */
public final class CompanionGameTests implements FabricGameTest {
    private static final int TIMEOUT = 400;

    @GameTest(template = FabricGameTest.EMPTY_STRUCTURE, batch = "tipcl_player_break", timeoutTicks = TIMEOUT)
    public void playerBreakRecordsContext(GameTestHelper helper) {
        ServerLevel level = helper.getLevel();
        MinecraftServer server = level.getServer();
        BlockPos rel = new BlockPos(1, 1, 1);
        BlockPos pos = helper.absolutePos(rel);
        helper.setBlock(rel, Blocks.STONE);

        int mark = JournalProbe.mark(server);
        ServerPlayer player = helper.makeMockServerPlayerInLevel();
        player.teleportTo(pos.getX() + 0.5, pos.getY(), pos.getZ() + 0.5);

        if (!player.gameMode.destroyBlock(pos)) {
            helper.fail("模拟玩家没能破坏 " + pos);
            return;
        }
        helper.assertBlockNotPresent(Blocks.STONE, rel);

        Segmenter.Op op = opAt(pos, CauseContext.PLAYER_BREAK);
        if (op == null) {
            helper.fail("破坏后没有生成 player.break 操作");
            return;
        }
        check(helper, player.getUUID().equals(op.player),
                "操作里的玩家 UUID 应为模拟玩家，实际 " + op.player);
        check(helper, "test-mock-player".equals(op.playerName),
                "操作里的玩家名应为 test-mock-player，实际 " + op.playerName);

        JournalProbe.Rec rec = JournalProbe.awaitBlock(server, mark, pos,
                CauseContext.PLAYER_BREAK, 5000L);
        if (rec == null) {
            helper.fail("journal 里没有 " + pos + " 的 player.break 记录");
            return;
        }
        check(helper, "minecraft:stone".equals(rec.from()), "旧状态应为 stone，实际 " + rec.from());
        check(helper, "minecraft:air".equals(rec.to()), "新状态应为 air，实际 " + rec.to());
        check(helper, "test-mock-player".equals(rec.playerName()),
                "journal 里的玩家名应为 test-mock-player，实际 " + rec.playerName());
        helper.succeed();
    }

    @GameTest(template = FabricGameTest.EMPTY_STRUCTURE, batch = "tipcl_player_place", timeoutTicks = TIMEOUT)
    public void playerPlaceRecordsContext(GameTestHelper helper) {
        ServerLevel level = helper.getLevel();
        MinecraftServer server = level.getServer();
        BlockPos rel = new BlockPos(2, 1, 2);
        BlockPos support = helper.absolutePos(rel);
        helper.setBlock(rel, Blocks.STONE);

        int mark = JournalProbe.mark(server);
        ServerPlayer player = helper.makeMockServerPlayerInLevel();
        player.setGameMode(GameType.CREATIVE);
        // 站远一点：脚下就是放置位时 isUnobstructed 会判碰撞，放置直接 FAIL。
        player.teleportTo(support.getX() + 2.5, support.getY() + 1.0, support.getZ() + 0.5);
        ItemStack stack = new ItemStack(Items.OAK_PLANKS);
        player.setItemInHand(InteractionHand.MAIN_HAND, stack);
        BlockHitResult hit = new BlockHitResult(Vec3.atCenterOf(support), Direction.UP, support, false);

        BlockPlaceContext placeContext = new BlockPlaceContext(player,
                InteractionHand.MAIN_HAND, stack, hit);
        Companion.LOGGER.info("[gametest] place canPlace={} clicked={} stateAtClicked={} stateAtSupport={}",
                placeContext.canPlace(), placeContext.getClickedPos(),
                level.getBlockState(placeContext.getClickedPos()),
                level.getBlockState(support));
        InteractionResult result = ((BlockItem) Blocks.OAK_PLANKS.asItem()).place(placeContext);
        Companion.LOGGER.info("[gametest] place result={} at {}", result, support.above());
        check(helper, result.consumesAction(), "放置没有生效：" + result);
        helper.assertBlockPresent(Blocks.OAK_PLANKS, rel.above());

        BlockPos placed = helper.absolutePos(rel.above());
        Segmenter.Op op = opAt(placed, CauseContext.PLAYER_PLACE);
        if (op == null) {
            helper.fail("放置后没有生成 player.place 操作");
            return;
        }
        check(helper, player.getUUID().equals(op.player),
                "放置操作里的玩家 UUID 不匹配");
        check(helper, "test-mock-player".equals(op.playerName),
                "放置操作里的玩家名应为 test-mock-player，实际 " + op.playerName);

        JournalProbe.Rec rec = JournalProbe.awaitBlock(server, mark, placed,
                CauseContext.PLAYER_PLACE, 5000L);
        if (rec == null) {
            helper.fail("journal 里没有 " + placed + " 的 player.place 记录");
            return;
        }
        check(helper, "minecraft:oak_planks".equals(rec.to()), "新状态应为 oak_planks，实际 " + rec.to());
        helper.succeed();
    }

    @GameTest(template = FabricGameTest.EMPTY_STRUCTURE, batch = "tipcl_command", timeoutTicks = TIMEOUT)
    public void commandMarksCommand(GameTestHelper helper) {
        ServerLevel level = helper.getLevel();
        MinecraftServer server = level.getServer();
        BlockPos rel = new BlockPos(5, 1, 5);
        BlockPos pos = helper.absolutePos(rel);
        int mark = JournalProbe.mark(server);

        CommandProbe probe = new CommandProbe();
        server.getCommands().performPrefixedCommand(
                CommandProbe.stack(server, 4, null, probe),
                "setblock " + pos.getX() + " " + pos.getY() + " " + pos.getZ()
                        + " minecraft:gold_block");
        helper.assertBlockPresent(Blocks.GOLD_BLOCK, rel);

        Segmenter.Op op = opAt(pos, CauseContext.COMMAND);
        if (op == null) {
            helper.fail("/setblock 没有生成 command 操作");
            return;
        }
        JournalProbe.Rec rec = JournalProbe.awaitBlock(server, mark, pos, CauseContext.COMMAND, 5000L);
        if (rec == null) {
            helper.fail("journal 里没有 " + pos + " 的 command 记录");
            return;
        }
        check(helper, "minecraft:gold_block".equals(rec.to()), "新状态应为 gold_block，实际 " + rec.to());
        helper.succeed();
    }

    @GameTest(template = FabricGameTest.EMPTY_STRUCTURE, batch = "tipcl_explosion", timeoutTicks = TIMEOUT)
    public void explosionMarksExplosion(GameTestHelper helper) {
        ServerLevel level = helper.getLevel();
        MinecraftServer server = level.getServer();
        for (int x = 2; x <= 4; x++) {
            for (int y = 1; y <= 3; y++) {
                for (int z = 2; z <= 4; z++) {
                    helper.setBlock(new BlockPos(x, y, z), Blocks.DIRT);
                }
            }
        }
        BlockPos center = helper.absolutePos(new BlockPos(3, 2, 3));
        int mark = JournalProbe.mark(server);

        level.explode(null, center.getX() + 0.5, center.getY() + 0.5, center.getZ() + 0.5,
                5.0F, Level.ExplosionInteraction.TNT);

        // 爆炸后的方块可能被后续刻的掉落/流体影响，先看记录再断言。
        Segmenter.Op op = opAt(center, CauseContext.EXPLOSION);
        if (op == null) {
            op = opAt(center, null);
        }
        if (op == null) {
            helper.fail("爆炸没有生成任何操作");
            return;
        }
        check(helper, CauseContext.EXPLOSION.equals(op.cause),
                "爆炸来源应为 explosion，实际 " + op.cause);

        JournalProbe.Rec rec = JournalProbe.awaitBlock(server, mark, center, CauseContext.EXPLOSION, 5000L);
        if (rec == null) {
            helper.fail("journal 里没有 " + center + " 的 explosion 记录");
            return;
        }
        check(helper, "minecraft:air".equals(rec.to()), "爆炸后应为 air，实际 " + rec.to());
        Companion.LOGGER.info("[gametest] explosion op={} blocks={}", op.id, op.blockCount());
        check(helper, op.blockCount() >= 5, "爆炸只记录了 " + op.blockCount() + " 块，太少");
        helper.succeed();
    }

    @GameTest(template = FabricGameTest.EMPTY_STRUCTURE, batch = "tipcl_container_undo", timeoutTicks = TIMEOUT)
    public void containerUndoAndRedo(GameTestHelper helper) {
        ServerLevel level = helper.getLevel();
        MinecraftServer server = level.getServer();
        // 前面的测试可能在 redo 栈里留了条目；这里要断言"栈空"，先清干净。
        InGameRollback.cancelAll();
        BlockPos rel = new BlockPos(3, 1, 3);
        BlockPos pos = helper.absolutePos(rel);
        helper.setBlock(rel, Blocks.CHEST);

        CommandProbe fill = new CommandProbe();
        server.getCommands().performPrefixedCommand(CommandProbe.stack(server, 4, null, fill),
                "item replace block " + pos.getX() + " " + pos.getY() + " " + pos.getZ()
                        + " container.0 with minecraft:diamond 1");

        // 方块实体的变化在维度刻末才进 journal/Segmenter，等两刻再找操作。
        helper.runAfterDelay(3L, () -> {
            Companion.LOGGER.info("[gametest] container step1 containerHasDiamond={}",
                    helper.getBlockState(rel).getBlock() == Blocks.CHEST);
            helper.assertContainerContains(rel, Items.DIAMOND);
            Segmenter.Op op = opAt(pos, CauseContext.COMMAND);
            Companion.LOGGER.info("[gametest] container step1 op={}", op == null ? "null" : op.id);
            if (op == null) {
                helper.fail("箱子内容变化没有生成 command 操作");
                return;
            }
            CommandProbe undo = new CommandProbe();
            server.getCommands().performPrefixedCommand(
                    CommandProbe.stack(server, 4, null, undo), "tipcl undo " + op.id);
            Companion.LOGGER.info("[gametest] container undo=" + undo.joined());
            if (!undo.saw("开始撤销")) {
                helper.fail("undo 应被接受：" + undo.joined());
                return;
            }

            helper.runAfterDelay(4L, () -> {
                Companion.LOGGER.info("[gametest] container step2 empty={}",
                        helper.getBlockEntity(rel) instanceof net.minecraft.world.Container c && c.isEmpty());
                helper.assertContainerEmpty(rel);

                CommandProbe undoAgain = new CommandProbe();
                server.getCommands().performPrefixedCommand(
                        CommandProbe.stack(server, 4, null, undoAgain), "tipcl undo " + op.id);
                check(helper, undoAgain.saw("没有需要撤回的方块"),
                        "重复 undo 的提示不对：" + undoAgain.joined());
                helper.assertContainerEmpty(rel);

                CommandProbe redo = new CommandProbe();
                server.getCommands().performPrefixedCommand(
                        CommandProbe.stack(server, 4, null, redo), "tipcl redo");
                if (!redo.saw("开始重做")) {
                    helper.fail("redo 应被接受：" + redo.joined());
                    return;
                }

                helper.runAfterDelay(4L, () -> {
                    Companion.LOGGER.info("[gametest] container step3 redo=" + redo.joined());
                    helper.assertContainerContains(rel, Items.DIAMOND);

                    CommandProbe redoAgain = new CommandProbe();
                    server.getCommands().performPrefixedCommand(
                            CommandProbe.stack(server, 4, null, redoAgain), "tipcl redo");
                    check(helper, redoAgain.saw("没有可以重做的撤销"),
                            "重复 redo 的提示不对：" + redoAgain.joined());
                    helper.assertContainerContains(rel, Items.DIAMOND);
                    helper.succeed();
                });
            });
        });
    }

    @GameTest(template = FabricGameTest.EMPTY_STRUCTURE, batch = "tipcl_cheats", timeoutTicks = TIMEOUT)
    public void singleplayerCheatGate(GameTestHelper helper) {
        ServerLevel level = helper.getLevel();
        MinecraftServer server = level.getServer();
        BlockPos rel = new BlockPos(4, 1, 4);
        BlockPos pos = helper.absolutePos(rel);

        CommandProbe setup = new CommandProbe();
        server.getCommands().performPrefixedCommand(CommandProbe.stack(server, 4, null, setup),
                "setblock " + pos.getX() + " " + pos.getY() + " " + pos.getZ()
                        + " minecraft:gold_block");
        Segmenter.Op op = opAt(pos, CauseContext.COMMAND);
        if (op == null) {
            helper.fail("准备用的 /setblock 没有生成操作");
            return;
        }

        ServerPlayer player = helper.makeMockServerPlayerInLevel();
        // 单人（集成服务器）的判定就是 singleplayerProfile 非空；专用服务端上把它设上，
        // 再配合 permission 0/2 的 source，就能走真实命令里的同一个分支。
        server.setSingleplayerProfile(player.getGameProfile());
        try {
            CommandProbe off = new CommandProbe();
            server.getCommands().performPrefixedCommand(
                    CommandProbe.stack(server, 0, player, off), "tipcl undo " + op.id);
            check(helper, off.saw("单人游戏需要开启作弊才能使用 /tipcl undo"),
                    "关作弊的提示文案不对：" + off.joined());
            check(helper, !off.saw("开始撤销"), "关作弊时不应真的开始撤销：" + off.joined());
            helper.assertBlockPresent(Blocks.GOLD_BLOCK, rel);

            CommandProbe on = new CommandProbe();
            server.getCommands().performPrefixedCommand(
                    CommandProbe.stack(server, 2, player, on), "tipcl undo " + op.id);
            check(helper, on.saw("开始撤销"), "开作弊的成功提示不对：" + on.joined());
        } finally {
            server.setSingleplayerProfile(null);
        }

        helper.runAfterDelay(4L, () -> {
            helper.assertBlockNotPresent(Blocks.GOLD_BLOCK, rel);
            helper.succeed();
        });
    }

    private static Segmenter.Op opAt(BlockPos pos, String cause) {
        List<Segmenter.Op> recent = Segmenter.recent(null, 50);
        for (Segmenter.Op op : recent) {
            if (cause != null && !cause.equals(op.cause)) {
                continue;
            }
            for (Segmenter.Change change : op.changes) {
                if (change.pos().equals(pos)) {
                    return op;
                }
            }
        }
        return null;
    }

    private static void check(GameTestHelper helper, boolean condition, String message) {
        if (!condition) {
            helper.fail(message);
        }
    }
}
