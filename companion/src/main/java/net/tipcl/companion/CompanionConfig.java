package net.tipcl.companion;

import java.io.IOException;
import java.nio.charset.StandardCharsets;
import java.nio.file.Files;
import java.nio.file.Path;

import com.google.gson.Gson;
import com.google.gson.GsonBuilder;
import com.google.gson.JsonSyntaxException;

/**
 * {@code <world>/tipcl/companion.json}. Values are clamped to sane ranges so a
 * hand-edited file can never break the recorder.
 */
public final class CompanionConfig {
    public boolean enabled = true;
    public boolean recordNatural = false;
    public int flushIntervalMs = 2000;
    public int queueCapacity = 200000;
    public long segmentMaxBytes = 8388608L;
    public InGame ingame = new InGame();

    public static final class InGame {
        public boolean enabled = true;
        public int blocksPerTick = 4096;
        public int confirmAbove = 20000;
        public boolean requireCheats = true;
    }

    private static final Gson GSON = new GsonBuilder().setPrettyPrinting().create();

    public static CompanionConfig loadOrCreate(Path file) {
        CompanionConfig cfg = new CompanionConfig();
        try {
            if (Files.exists(file)) {
                String text = Files.readString(file, StandardCharsets.UTF_8);
                CompanionConfig parsed = GSON.fromJson(text, CompanionConfig.class);
                if (parsed != null) {
                    cfg = parsed;
                }
            } else {
                if (file.getParent() != null) {
                    Files.createDirectories(file.getParent());
                }
                Files.writeString(file, GSON.toJson(cfg), StandardCharsets.UTF_8);
            }
        } catch (IOException | JsonSyntaxException e) {
            Companion.LOGGER.warn("Could not read {}; using defaults", file, e);
        }
        cfg.normalize();
        return cfg;
    }

    private void normalize() {
        if (ingame == null) {
            ingame = new InGame();
        }
        flushIntervalMs = clamp(flushIntervalMs, 100, 60_000);
        queueCapacity = clamp(queueCapacity, 1_000, 5_000_000);
        if (segmentMaxBytes < 1024L) {
            segmentMaxBytes = 1024L;
        }
        if (segmentMaxBytes > 1L << 30) {
            segmentMaxBytes = 1L << 30;
        }
        ingame.blocksPerTick = clamp(ingame.blocksPerTick, 1, 262_144);
        ingame.confirmAbove = clamp(ingame.confirmAbove, 0, Integer.MAX_VALUE);
    }

    private static int clamp(int value, int min, int max) {
        return Math.max(min, Math.min(max, value));
    }
}
