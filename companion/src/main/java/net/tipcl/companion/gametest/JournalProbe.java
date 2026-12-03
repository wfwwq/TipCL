package net.tipcl.companion.gametest;

import java.io.IOException;
import java.nio.charset.StandardCharsets;
import java.nio.file.Files;
import java.nio.file.Path;
import java.nio.file.Paths;
import java.util.ArrayList;
import java.util.HashMap;
import java.util.List;
import java.util.Map;

import com.google.gson.JsonObject;
import com.google.gson.JsonParser;

import net.minecraft.core.BlockPos;
import net.minecraft.server.MinecraftServer;
import net.minecraft.world.level.storage.LevelResource;

import net.tipcl.companion.Companion;
import net.tipcl.companion.rollback.Segmenter;

/**
 * GameTest 专用 journal 探针：直接读正在写的 NDJSON 段，确认记录真的落盘，
 * 而不是只验证内存里的 {@link Segmenter}。
 *
 * <p>写盘线程每 {@code flushIntervalMs} 刷一次，gametest 的配置把它压到 100ms。
 * 探针按行号增量断言，同一个会话（gametest 里所有测试共用一个 journal）中先跑的
 * 测试不会污染后跑的断言；字符串表和玩家表在整份文件里解析，因为后面记录引用的
 * 索引可能定义在更早的行。</p>
 */
final class JournalProbe {
    record Rec(String type, long q, int x, int y, int z, String cause, String playerName,
               String from, String to) {
    }

    private JournalProbe() {
    }

    /** 当前已写出的完整行数；测试开始时调用，只断言这之后追加的记录。 */
    static int mark(MinecraftServer server) {
        return lines(server).size();
    }

    static Rec awaitBlock(MinecraftServer server, int fromLine, BlockPos pos, String cause,
                          long timeoutMs) {
        long deadline = System.currentTimeMillis() + timeoutMs;
        do {
            for (Rec rec : read(server, fromLine)) {
                if ("blk".equals(rec.type()) && cause.equals(rec.cause())
                        && rec.x() == pos.getX() && rec.y() == pos.getY() && rec.z() == pos.getZ()) {
                    return rec;
                }
            }
            try {
                Thread.sleep(50L);
            } catch (InterruptedException e) {
                Thread.currentThread().interrupt();
                return null;
            }
        } while (System.currentTimeMillis() < deadline);
        return null;
    }

    private static List<Rec> read(MinecraftServer server, int fromLine) {
        List<String> lines = lines(server);
        List<JsonObject> objects = new ArrayList<>(lines.size());
        Map<Integer, String> strings = new HashMap<>();
        Map<Integer, String[]> players = new HashMap<>();
        for (String line : lines) {
            if (line.isEmpty()) {
                continue;
            }
            try {
                JsonObject object = JsonParser.parseString(line).getAsJsonObject();
                objects.add(object);
                switch (object.get("t").getAsString()) {
                    case "str" -> strings.put(object.get("i").getAsInt(), object.get("s").getAsString());
                    case "plr" -> players.put(object.get("i").getAsInt(),
                            new String[]{object.get("uuid").getAsString(), object.get("name").getAsString()});
                    default -> {
                    }
                }
            } catch (RuntimeException ignored) {
                // 写盘线程可能正在写最后一行；下一次轮询再读。
            }
        }
        List<Rec> result = new ArrayList<>();
        for (int i = fromLine; i < objects.size(); i++) {
            JsonObject object = objects.get(i);
            String type = object.get("t").getAsString();
            if (!"blk".equals(type) && !"be".equals(type)) {
                continue;
            }
            String cause = strings.get(object.get("c").getAsInt());
            String playerName = null;
            if (object.has("p")) {
                String[] player = players.get(object.get("p").getAsInt());
                playerName = player == null ? null : player[1];
            }
            String from = "blk".equals(type) ? strings.get(object.get("f").getAsInt()) : null;
            String to = "blk".equals(type) ? strings.get(object.get("to").getAsInt()) : null;
            result.add(new Rec(type, object.get("q").getAsLong(),
                    object.get("x").getAsInt(), object.get("y").getAsInt(), object.get("z").getAsInt(),
                    cause, playerName, from, to));
        }
        return result;
    }

    private static List<String> lines(MinecraftServer server) {
        Path file = directory(server).resolve(Companion.sessionId() + ".000.tjl");
        if (!Files.isRegularFile(file)) {
            return List.of();
        }
        try {
            return Files.readAllLines(file, StandardCharsets.UTF_8);
        } catch (IOException e) {
            return List.of();
        }
    }

    private static Path directory(MinecraftServer server) {
        String override = System.getProperty("tipcl.journal");
        if (override != null && !override.isBlank()) {
            return Paths.get(override.trim());
        }
        return server.getWorldPath(LevelResource.ROOT).resolve("tipcl").resolve("journal");
    }
}
