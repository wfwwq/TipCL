package net.tipcl.companion.record;

import java.util.ArrayList;
import java.util.HashMap;
import java.util.List;
import java.util.Map;
import java.util.concurrent.ConcurrentHashMap;
import java.util.concurrent.atomic.AtomicInteger;

import net.tipcl.companion.journal.JournalWriter;
import net.tipcl.companion.journal.Records;

/**
 * The shared string table of the v1 contract ({@code t:"str"}). It carries
 * canonical block states, dimension ids and cause names.
 */
public final class StringTable {
    private final JournalWriter journal;
    private final ConcurrentHashMap<String, Integer> ids = new ConcurrentHashMap<>();
    private final AtomicInteger next = new AtomicInteger();
    private final Map<Integer, String> values = new HashMap<>();
    private final List<String> dimensions = new ArrayList<>();

    public StringTable(JournalWriter journal) {
        this.journal = journal;
    }

    public int intern(String value) {
        Integer existing = ids.get(value);
        if (existing != null) {
            return existing;
        }
        synchronized (this) {
            existing = ids.get(value);
            if (existing != null) {
                return existing;
            }
            int id = next.getAndIncrement();
            ids.put(value, id);
            values.put(id, value);
            journal.submit(Records.string(id, value), "str", 0L, null);
            return id;
        }
    }

    public int internDimension(String value) {
        int id = intern(value);
        synchronized (this) {
            if (!dimensions.contains(value)) {
                dimensions.add(value);
            }
        }
        return id;
    }

    public synchronized List<String> dimensionValues() {
        return new ArrayList<>(dimensions);
    }

    public synchronized Map<Integer, String> allValues() {
        return new HashMap<>(values);
    }
}
