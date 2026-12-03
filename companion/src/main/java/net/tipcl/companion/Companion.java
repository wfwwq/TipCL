package net.tipcl.companion;

import java.io.IOException;
import java.nio.charset.StandardCharsets;
import java.nio.file.Files;
import java.nio.file.Path;
import java.nio.file.Paths;
import java.time.LocalDateTime;
import java.time.format.DateTimeFormatter;
import java.util.UUID;
import java.util.concurrent.ThreadLocalRandom;
import java.util.concurrent.atomic.AtomicBoolean;

import net.fabricmc.api.ModInitializer;
import net.fabricmc.loader.api.FabricLoader;
import net.minecraft.SharedConstants;
import net.minecraft.server.MinecraftServer;
import net.minecraft.world.level.storage.LevelResource;

import net.tipcl.companion.journal.JournalWriter;
import net.tipcl.companion.record.Recorder;
import net.tipcl.companion.rollback.InGameRollback;

import org.slf4j.Logger;
import org.slf4j.LoggerFactory;

/**
 * Entry point of the TipCL companion mod.
 *
 * <p>All heavy lifting happens on the server thread; this class only owns the
 * handshake properties, the per-session journal and the world-level config.
 * Every mixin entry point calls into here through null-safe static methods so
 * that a failure can never take the game down.</p>
 */
public final class Companion implements ModInitializer {
    public static final String MOD_ID = "tipcl-companion";
    public static final Logger LOGGER = LoggerFactory.getLogger(MOD_ID);
    public static final String DEFAULT_MC_VERSION = "1.21.1";

    private static final DateTimeFormatter SESSION_TIME = DateTimeFormatter.ofPattern("yyyyMMdd-HHmmss");

    private static final AtomicBoolean INITIALIZED = new AtomicBoolean();
    private static final AtomicBoolean SHUTDOWN = new AtomicBoolean();
    private static final AtomicBoolean FAILED = new AtomicBoolean();

    private static volatile CompanionConfig config;
    private static volatile JournalWriter journal;
    private static volatile String sessionId = "unknown";
    private static volatile String worldId = "unknown";
    private static volatile String mcVersion = DEFAULT_MC_VERSION;
    private static volatile String modVersion = "0.1.0";
    private static volatile Path worldRoot;
    private static volatile Path journalDir;
    private static volatile long lastHeartbeatMs;
    private static volatile int serverTick;
    private static volatile Throwable failure;

    @Override
    public void onInitialize() {
        try {
            modVersion = FabricLoader.getInstance()
                    .getModContainer(MOD_ID)
                    .map(c -> c.getMetadata().getVersion().getFriendlyString())
                    .orElse("0.1.0");
            String handshakeMc = System.getProperty("tipcl.mc");
            if (handshakeMc != null && !handshakeMc.isBlank()) {
                mcVersion = handshakeMc.trim();
            } else {
                mcVersion = SharedConstants.getCurrentVersion().getName();
            }
            LOGGER.info("TipCL companion {} loaded (mc {}, handshake {})", modVersion, mcVersion, handshakeMc != null);
        } catch (Throwable t) {
            // Mod initialisation must never crash the game.
            fail(t);
        }
    }

    /**
     * Called from the MinecraftServer tick mixin before anything else in a tick.
     * The first call performs the (deferred) world-level initialisation, because
     * the world directory is only known once the server exists.
     */
    public static void ensureInitialized(MinecraftServer server) {
        if (INITIALIZED.get() || FAILED.get()) {
            return;
        }
        if (!INITIALIZED.compareAndSet(false, true)) {
            return;
        }
        try {
            Path root = server.getWorldPath(LevelResource.ROOT);
            worldRoot = root;
            Path tipclDir = root.resolve("tipcl");
            Files.createDirectories(tipclDir);

            config = CompanionConfig.loadOrCreate(configOverride(tipclDir));
            if (!config.enabled) {
                LOGGER.info("TipCL companion disabled by config at {}", tipclDir.resolve("companion.json"));
                return;
            }

            worldId = loadOrCreateWorldId(tipclDir);
            String propertySession = System.getProperty("tipcl.session");
            sessionId = (propertySession == null || propertySession.isBlank())
                    ? generateSessionId()
                    : propertySession.trim();

            String journalOverride = System.getProperty("tipcl.journal");
            journalDir = (journalOverride == null || journalOverride.isBlank())
                    ? tipclDir.resolve("journal")
                    : Paths.get(journalOverride.trim()).toAbsolutePath();

            JournalWriter writer = new JournalWriter(journalDir, sessionId, worldId, mcVersion, modVersion,
                    dataVersion(), config);
            Recorder.init(writer, config);
            journal = writer;
            InGameRollback.init(server);
            lastHeartbeatMs = System.currentTimeMillis();
            LOGGER.info("TipCL companion recording session {} for world {} into {}",
                    sessionId, worldId, journalDir);
        } catch (Throwable t) {
            fail(t);
        }
    }

    private static Path configOverride(Path tipclDir) {
        String property = System.getProperty("tipcl.companion.config");
        if (property != null && !property.isBlank()) {
            return Paths.get(property.trim()).toAbsolutePath();
        }
        return tipclDir.resolve("companion.json");
    }

    private static String loadOrCreateWorldId(Path tipclDir) throws IOException {
        Path file = tipclDir.resolve("world-id");
        if (Files.exists(file)) {
            String existing = Files.readString(file, StandardCharsets.UTF_8).trim();
            if (!existing.isEmpty()) {
                return existing;
            }
        }
        String generated = UUID.randomUUID().toString();
        Files.writeString(file, generated + System.lineSeparator(), StandardCharsets.UTF_8);
        return generated;
    }

    private static String generateSessionId() {
        String stamp = SESSION_TIME.format(LocalDateTime.now());
        String suffix = Integer.toHexString(ThreadLocalRandom.current().nextInt(0x10000));
        return stamp + "-" + "0000".substring(suffix.length()) + suffix;
    }

    /** Called from the MinecraftServer tick mixin at the head of every tick. */
    public static void onServerTickStart(MinecraftServer server) {
        if (FAILED.get()) {
            return;
        }
        ensureInitialized(server);
        if (!INITIALIZED.get() || config == null) {
            return;
        }
        serverTick = server.getTickCount() + 1;
        if (journal == null) {
            return;
        }
        try {
            Recorder.onServerTickStart(serverTick);
        } catch (Throwable t) {
            fail(t);
        }
    }

    /** Called from the MinecraftServer tick mixin at the end of every tick. */
    public static void onServerTickEnd(MinecraftServer server) {
        if (journal == null || FAILED.get()) {
            return;
        }
        try {
            Recorder.flushNatural(serverTick);
            InGameRollback.onServerTick(server);
            long now = System.currentTimeMillis();
            if (now - lastHeartbeatMs >= 30_000L) {
                lastHeartbeatMs = now;
                journal.heartbeat(now, serverTick);
            }
        } catch (Throwable t) {
            fail(t);
        }
    }

    /** Called from the MinecraftServer stop mixin. */
    public static void shutdown(MinecraftServer server, String reason) {
        if (!SHUTDOWN.compareAndSet(false, true)) {
            return;
        }
        JournalWriter writer = journal;
        journal = null;
        try {
            Recorder.disable();
            InGameRollback.cancelAll();
            if (writer != null) {
                writer.shutdown(reason);
            }
        } catch (Throwable t) {
            LOGGER.error("TipCL companion shutdown failed", t);
        }
    }

    /**
     * Central failure sink. Recording is disabled and one {@code err} record is
     * written (best effort); the game keeps running.
     */
    public static void fail(Throwable t) {
        if (t == null) {
            return;
        }
        if (!FAILED.compareAndSet(false, true)) {
            LOGGER.debug("TipCL companion: secondary failure suppressed", t);
            return;
        }
        failure = t;
        LOGGER.error("TipCL companion disabled after an internal failure", t);
        Recorder.disable();
        String message = shortMessage(t);
        JournalWriter writer = journal;
        if (writer != null) {
            try {
                writer.error(message);
            } catch (Throwable ignored) {
                // already as safe as it gets
            }
        } else {
            emergencyError(message);
        }
    }

    private static void emergencyError(String message) {
        Path dir = journalDir;
        if (dir == null && worldRoot != null) {
            dir = worldRoot.resolve("tipcl").resolve("journal");
        }
        if (dir == null) {
            return;
        }
        try {
            Files.createDirectories(dir);
            String line = "{\"t\":\"err\",\"ts\":" + System.currentTimeMillis()
                    + ",\"msg\":\"" + escape(message) + "\"}" + System.lineSeparator();
            Files.writeString(dir.resolve(sessionId + ".000.tjl"), line,
                    StandardCharsets.UTF_8, java.nio.file.StandardOpenOption.CREATE,
                    java.nio.file.StandardOpenOption.APPEND);
        } catch (Throwable ignored) {
            // nothing else we can do without crashing the game
        }
    }

    private static String shortMessage(Throwable t) {
        String text = t.getClass().getName();
        String message = t.getMessage();
        if (message != null && !message.isBlank()) {
            text += ": " + message;
        }
        return text.length() > 500 ? text.substring(0, 500) : text;
    }

    private static String escape(String s) {
        StringBuilder out = new StringBuilder(s.length() + 8);
        for (int i = 0; i < s.length(); i++) {
            char c = s.charAt(i);
            switch (c) {
                case '"' -> out.append("\\\"");
                case '\\' -> out.append("\\\\");
                case '\n' -> out.append("\\n");
                case '\r' -> out.append("\\r");
                case '\t' -> out.append("\\t");
                default -> {
                    if (c < 0x20) {
                        out.append(String.format("\\u%04x", (int) c));
                    } else {
                        out.append(c);
                    }
                }
            }
        }
        return out.toString();
    }

    public static boolean isActive() {
        return journal != null && !FAILED.get();
    }

    public static CompanionConfig config() {
        return config;
    }

    public static JournalWriter journal() {
        return journal;
    }

    public static String sessionId() {
        return sessionId;
    }

    public static String worldId() {
        return worldId;
    }

    public static String mcVersion() {
        return mcVersion;
    }

    public static String modVersion() {
        return modVersion;
    }

    public static int serverTick() {
        return serverTick;
    }

    public static Throwable failure() {
        return failure;
    }

    public static boolean ingameCommandsAllowed() {
        CompanionConfig cfg = config;
        return cfg != null && cfg.enabled && cfg.ingame.enabled;
    }

    /** Data version used in the header, resolved from the running game. */
    public static int dataVersion() {
        try {
            return SharedConstants.getCurrentVersion().getDataVersion().getVersion();
        } catch (Throwable ignored) {
            return 3955;
        }
    }
}
