package net.tipcl.companion.record;

import java.util.concurrent.ConcurrentLinkedQueue;
import java.util.concurrent.atomic.AtomicInteger;

import net.tipcl.companion.journal.JournalWriter;

/**
 * Bounded, lock-free hand-off between the server thread and the journal writer
 * thread. {@code offer} never blocks: a full queue drops the record instead of
 * stalling the server tick.
 */
public final class RecordQueue {
    private final ConcurrentLinkedQueue<JournalWriter.Entry> queue = new ConcurrentLinkedQueue<>();
    private final AtomicInteger size = new AtomicInteger();
    private final int capacity;

    public RecordQueue(int capacity) {
        this.capacity = capacity;
    }

    public boolean offer(JournalWriter.Entry entry) {
        while (true) {
            int current = size.get();
            if (current >= capacity) {
                return false;
            }
            if (size.compareAndSet(current, current + 1)) {
                queue.offer(entry);
                return true;
            }
        }
    }

    public JournalWriter.Entry poll() {
        JournalWriter.Entry entry = queue.poll();
        if (entry != null) {
            size.decrementAndGet();
        }
        return entry;
    }

    public boolean isEmpty() {
        return queue.isEmpty();
    }

    public int size() {
        return size.get();
    }
}
