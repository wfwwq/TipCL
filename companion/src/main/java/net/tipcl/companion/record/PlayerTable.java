package net.tipcl.companion.record;

import java.util.ArrayList;
import java.util.HashMap;
import java.util.List;
import java.util.Map;
import java.util.UUID;

import net.tipcl.companion.journal.JournalWriter;
import net.tipcl.companion.journal.Records;

/** Player table of the v1 contract ({@code t:"plr"}). */
public final class PlayerTable {
    public record PlayerInfo(int index, String uuid, String name) {
    }

    private final JournalWriter journal;
    private final Map<UUID, Integer> ids = new HashMap<>();
    private final Map<UUID, String> names = new HashMap<>();
    private final List<PlayerInfo> values = new ArrayList<>();

    public PlayerTable(JournalWriter journal) {
        this.journal = journal;
    }

    public synchronized int intern(UUID uuid, String name) {
        Integer existing = ids.get(uuid);
        String resolved = (name == null || name.isBlank()) ? "unknown" : name;
        if (existing != null) {
            if (!resolved.equals(names.get(uuid))) {
                names.put(uuid, resolved);
                journal.submit(Records.player(existing, uuid.toString(), resolved), "plr", 0L, null);
            }
            return existing;
        }
        int id = values.size();
        ids.put(uuid, id);
        names.put(uuid, resolved);
        values.add(new PlayerInfo(id, uuid.toString(), resolved));
        journal.submit(Records.player(id, uuid.toString(), resolved), "plr", 0L, null);
        return id;
    }

    public synchronized List<PlayerInfo> values() {
        return new ArrayList<>(values);
    }
}
