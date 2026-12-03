package net.tipcl.companion.journal;

import java.io.BufferedOutputStream;
import java.io.FileOutputStream;
import java.io.IOException;
import java.io.InputStream;
import java.io.OutputStream;
import java.nio.charset.StandardCharsets;
import java.nio.file.Files;
import java.nio.file.Path;
import java.nio.file.StandardCopyOption;
import java.security.MessageDigest;
import java.util.ArrayList;
import java.util.HashMap;
import java.util.List;
import java.util.Map;
import java.util.concurrent.TimeUnit;
import java.util.concurrent.atomic.AtomicBoolean;
import java.util.concurrent.atomic.AtomicLong;
import java.util.zip.GZIPOutputStream;

import com.google.gson.GsonBuilder;
import com.google.gson.JsonArray;
import com.google.gson.JsonObject;

import net.tipcl.companion.Companion;
import net.tipcl.companion.CompanionConfig;
import net.tipcl.companion.record.PlayerTable;
import net.tipcl.companion.record.RecordQueue;
import net.tipcl.companion.record.StringTable;

/**
 * Owns the NDJSON segment files and the writer thread.
 *
 * <p>Segments rotate at {@code segmentMaxBytes} (default 8 MiB) or after five
 * minutes; the finished segment is gzipped in place and the next one is opened.
 * A normal shutdown writes {@code end}, compresses the final segment and writes
 * {@code <session>.idx.json}.</p>
 */
public final class JournalWriter {
    private static final long SEGMENT_MAX_MILLIS = 5L * 60L * 1000L;

    public static final class Entry {
        public final String json;
        public final String type;
        public final long ts;
        public final String cause;

        public Entry(String json, String type, long ts, String cause) {
            this.json = json;
            this.type = type;
            this.ts = ts;
            this.cause = cause;
        }
    }

    private record SegmentInfo(String name, long bytes, String sha256) {
    }

    private final Path directory;
    private final String session;
    private final String worldId;
    private final String mcVersion;
    private final String modVersion;
    private final int dataVersion;
    private final CompanionConfig config;
    private final long startMs = System.currentTimeMillis();
    private final RecordQueue queue;
    private final Thread thread;
    private final AtomicLong sequence = new AtomicLong();
    private final AtomicLong dropped = new AtomicLong();
    private final AtomicBoolean stopping = new AtomicBoolean();
    private final AtomicBoolean healthy = new AtomicBoolean(true);
    private final List<SegmentInfo> segments = new ArrayList<>();
    private final Map<String, Long> typeCounts = new HashMap<>();
    private final Map<String, Long> causeCounts = new HashMap<>();

    private volatile String stopReason = "normal";
    private volatile StringTable strings;
    private volatile PlayerTable players;

    // Writer-thread state only.
    private FileOutputStream fileOut;
    private OutputStream out;
    private int segmentIndex;
    private long segmentBytes;
    private long segmentStartedMs;
    private long linesWritten;
    private long recordCount;
    private long firstTs;
    private long lastTs;

    public JournalWriter(Path directory, String session, String worldId, String mcVersion,
                         String modVersion, int dataVersion, CompanionConfig config) throws IOException {
        this.directory = directory;
        this.session = session;
        this.worldId = worldId;
        this.mcVersion = mcVersion;
        this.modVersion = modVersion;
        this.dataVersion = dataVersion;
        this.config = config;
        this.queue = new RecordQueue(config.queueCapacity);

        Files.createDirectories(directory);
        openSegment(0);
        writeLine(Records.toJson(Records.header(session, worldId, mcVersion, "fabric",
                modVersion, dataVersion, startMs)).getBytes(StandardCharsets.UTF_8));
        linesWritten++;

        this.thread = new Thread(this::run, "tipcl-journal-" + session);
        this.thread.setDaemon(true);
        this.thread.start();
    }

    public void attachTables(StringTable strings, PlayerTable players) {
        this.strings = strings;
        this.players = players;
    }

    public boolean isHealthy() {
        return healthy.get();
    }

    /** Monotonic per-session record sequence; gaps are legal after dropped writes. */
    public long nextQ() {
        return sequence.incrementAndGet();
    }

    public boolean submit(JsonObject record, String type, long ts, String cause) {
        if (!healthy.get()) {
            return false;
        }
        Entry entry = new Entry(Records.toJson(record), type, ts, cause);
        boolean ok = queue.offer(entry);
        if (!ok) {
            dropped.incrementAndGet();
        }
        return ok;
    }

    public boolean submit(Entry entry) {
        if (!healthy.get()) {
            return false;
        }
        boolean ok = queue.offer(entry);
        if (!ok) {
            dropped.incrementAndGet();
        }
        return ok;
    }

    public void heartbeat(long ts, int tick) {
        submit(Records.heartbeat(ts, tick), "hb", ts, null);
    }

    public void error(String message) {
        submit(Records.error(System.currentTimeMillis(), message), "err",
                System.currentTimeMillis(), null);
    }

    public void shutdown(String reason) {
        if (!stopping.compareAndSet(false, true)) {
            return;
        }
        stopReason = reason;
        try {
            thread.join(20_000L);
            if (thread.isAlive()) {
                Companion.LOGGER.warn("TipCL journal writer did not stop within 20s");
                healthy.set(false);
            }
        } catch (InterruptedException e) {
            Thread.currentThread().interrupt();
        }
    }

    private void run() {
        long lastFlush = System.nanoTime();
        int sinceFlush = 0;
        try {
            while (true) {
                Entry entry = queue.poll();
                if (entry == null) {
                    if (stopping.get() && queue.isEmpty()) {
                        break;
                    }
                    sleepBriefly();
                    if (elapsedMs(lastFlush) >= config.flushIntervalMs) {
                        flush();
                        lastFlush = System.nanoTime();
                        sinceFlush = 0;
                        rotateIfNeeded();
                    }
                    continue;
                }

                writeEntry(entry);
                sinceFlush++;
                int drained = 0;
                while (drained++ < 4096) {
                    Entry next = queue.poll();
                    if (next == null) {
                        break;
                    }
                    writeEntry(next);
                    sinceFlush++;
                }

                if (sinceFlush >= 2000 || elapsedMs(lastFlush) >= config.flushIntervalMs) {
                    flush();
                    lastFlush = System.nanoTime();
                    sinceFlush = 0;
                    rotateIfNeeded();
                }
            }

            writeLine(Records.toJson(Records.end(System.currentTimeMillis(), stopReason))
                    .getBytes(StandardCharsets.UTF_8));
            linesWritten++;
            flush();
            closeSegment();
            gzipCurrentSegment();
            writeIndex();
        } catch (Throwable t) {
            healthy.set(false);
            Companion.LOGGER.error("TipCL journal writer failed", t);
            Companion.fail(t);
            try {
                closeSegment();
            } catch (Throwable ignored) {
                // nothing safe left to do
            }
        }
    }

    private void writeEntry(Entry entry) throws IOException {
        writeLine(entry.json.getBytes(StandardCharsets.UTF_8));
        linesWritten++;
        typeCounts.merge(entry.type, 1L, Long::sum);
        if (entry.cause != null) {
            causeCounts.merge(entry.cause, 1L, Long::sum);
        }
        if (entry.ts > 0) {
            if (firstTs == 0L) {
                firstTs = entry.ts;
            }
            lastTs = Math.max(lastTs, entry.ts);
        }
        switch (entry.type) {
            case "blk", "be", "nat", "rb" -> recordCount++;
            default -> {
            }
        }
    }

    private void writeLine(byte[] bytes) throws IOException {
        out.write(bytes);
        out.write('\n');
        segmentBytes += bytes.length + 1L;
    }

    private void flush() throws IOException {
        if (out != null) {
            out.flush();
            if (fileOut != null) {
                fileOut.getChannel().force(false);
            }
        }
    }

    private void rotateIfNeeded() throws IOException {
        long elapsed = System.currentTimeMillis() - segmentStartedMs;
        if (segmentBytes < config.segmentMaxBytes && elapsed < SEGMENT_MAX_MILLIS) {
            return;
        }
        closeSegment();
        gzipCurrentSegment();
        segmentIndex++;
        openSegment(segmentIndex);
    }

    private void openSegment(int index) throws IOException {
        segmentIndex = index;
        String name = segmentName(index, false);
        Path path = directory.resolve(name);
        fileOut = new FileOutputStream(path.toFile(), true);
        out = new BufferedOutputStream(fileOut, 64 * 1024);
        segmentBytes = Files.exists(path) ? Files.size(path) : 0L;
        segmentStartedMs = System.currentTimeMillis();
    }

    private void closeSegment() throws IOException {
        if (out != null) {
            out.flush();
            if (fileOut != null) {
                fileOut.getChannel().force(false);
            }
            out.close();
        }
        out = null;
        fileOut = null;
    }

    private void gzipCurrentSegment() throws IOException {
        Path raw = directory.resolve(segmentName(segmentIndex, false));
        if (!Files.exists(raw)) {
            return;
        }
        Path gz = directory.resolve(segmentName(segmentIndex, true));
        Path temp = directory.resolve(segmentName(segmentIndex, true) + ".tmp");
        try (InputStream in = Files.newInputStream(raw);
             OutputStream file = Files.newOutputStream(temp);
             GZIPOutputStream gzip = new GZIPOutputStream(file, 64 * 1024)) {
            in.transferTo(gzip);
        }
        Files.move(temp, gz, StandardCopyOption.REPLACE_EXISTING);
        Files.deleteIfExists(raw);
        segments.add(new SegmentInfo(gz.getFileName().toString(), Files.size(gz), sha256(gz)));
    }

    private String segmentName(int index, boolean gzip) {
        String base = session + "." + String.format("%03d", index) + ".tjl";
        return gzip ? base + ".gz" : base;
    }

    private void writeIndex() throws IOException {
        JsonObject index = new JsonObject();
        index.addProperty("v", 1);
        index.addProperty("session", session);
        index.addProperty("world", worldId);
        index.addProperty("mc", mcVersion);
        index.addProperty("loader", "fabric");
        index.addProperty("mod", modVersion);
        index.addProperty("dv", dataVersion);
        index.addProperty("start", startMs);
        index.addProperty("end", System.currentTimeMillis());
        index.addProperty("reason", stopReason);
        index.addProperty("lines", linesWritten);
        index.addProperty("records", recordCount);
        index.addProperty("dropped", dropped.get());

        JsonObject types = new JsonObject();
        typeCounts.forEach(types::addProperty);
        index.add("types", types);

        JsonObject causes = new JsonObject();
        causeCounts.forEach(causes::addProperty);
        index.add("causes", causes);

        index.addProperty("firstTs", firstTs);
        index.addProperty("lastTs", lastTs);

        JsonArray dimensions = new JsonArray();
        StringTable stringTable = strings;
        if (stringTable != null) {
            for (String value : stringTable.dimensionValues()) {
                dimensions.add(value);
            }
        }
        index.add("dimensions", dimensions);

        JsonArray playerArray = new JsonArray();
        PlayerTable playerTable = players;
        if (playerTable != null) {
            for (PlayerTable.PlayerInfo info : playerTable.values()) {
                JsonObject p = new JsonObject();
                p.addProperty("i", info.index());
                p.addProperty("uuid", info.uuid());
                p.addProperty("name", info.name());
                playerArray.add(p);
            }
        }
        index.add("players", playerArray);

        JsonArray segmentArray = new JsonArray();
        for (SegmentInfo segment : segments) {
            JsonObject s = new JsonObject();
            s.addProperty("name", segment.name());
            s.addProperty("bytes", segment.bytes());
            s.addProperty("sha256", segment.sha256());
            segmentArray.add(s);
        }
        index.add("segments", segmentArray);

        Path file = directory.resolve(session + ".idx.json");
        Files.writeString(file, new GsonBuilder().setPrettyPrinting().create().toJson(index),
                StandardCharsets.UTF_8);
    }

    private static String sha256(Path file) throws IOException {
        try {
            MessageDigest digest = MessageDigest.getInstance("SHA-256");
            try (InputStream in = Files.newInputStream(file)) {
                byte[] buffer = new byte[64 * 1024];
                int read;
                while ((read = in.read(buffer)) >= 0) {
                    digest.update(buffer, 0, read);
                }
            }
            byte[] hash = digest.digest();
            StringBuilder sb = new StringBuilder(hash.length * 2);
            for (byte b : hash) {
                sb.append(Character.forDigit((b >> 4) & 0xF, 16));
                sb.append(Character.forDigit(b & 0xF, 16));
            }
            return sb.toString();
        } catch (Exception e) {
            throw new IOException("sha256", e);
        }
    }

    private static long elapsedMs(long sinceNanos) {
        return TimeUnit.NANOSECONDS.toMillis(System.nanoTime() - sinceNanos);
    }

    private static void sleepBriefly() {
        try {
            Thread.sleep(10L);
        } catch (InterruptedException e) {
            Thread.currentThread().interrupt();
        }
    }

}
