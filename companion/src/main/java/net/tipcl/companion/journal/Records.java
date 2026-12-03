package net.tipcl.companion.journal;

import java.util.Base64;
import java.util.List;

import com.google.gson.Gson;
import com.google.gson.JsonArray;
import com.google.gson.JsonObject;

/**
 * Builders for the v1 journal contract. Keeping every field name in one file
 * makes it easy to diff against the launcher's {@code JournalReader}.
 */
public final class Records {
    public static final Gson GSON = new com.google.gson.GsonBuilder().serializeNulls().create();

    private Records() {
    }

    public static JsonObject header(String session, String world, String mc, String loader,
                                    String mod, int dataVersion, long start) {
        JsonObject o = new JsonObject();
        o.addProperty("t", "hdr");
        o.addProperty("v", 1);
        o.addProperty("session", session);
        o.addProperty("world", world);
        o.addProperty("mc", mc);
        o.addProperty("loader", loader);
        o.addProperty("mod", mod);
        o.addProperty("dv", dataVersion);
        o.addProperty("start", start);
        return o;
    }

    public static JsonObject string(int index, String value) {
        JsonObject o = new JsonObject();
        o.addProperty("t", "str");
        o.addProperty("i", index);
        o.addProperty("s", value);
        return o;
    }

    public static JsonObject player(int index, String uuid, String name) {
        JsonObject o = new JsonObject();
        o.addProperty("t", "plr");
        o.addProperty("i", index);
        o.addProperty("uuid", uuid);
        o.addProperty("name", name);
        return o;
    }

    public static JsonObject block(long q, long ts, int tick, int dimension,
                                   int x, int y, int z, int from, int to,
                                   int cause, Integer player) {
        JsonObject o = new JsonObject();
        o.addProperty("t", "blk");
        o.addProperty("q", q);
        o.addProperty("ts", ts);
        o.addProperty("tick", tick);
        o.addProperty("d", dimension);
        o.addProperty("x", x);
        o.addProperty("y", y);
        o.addProperty("z", z);
        o.addProperty("f", from);
        o.addProperty("to", to);
        o.addProperty("c", cause);
        if (player != null) {
            o.addProperty("p", player);
        }
        return o;
    }

    public static JsonObject blockEntity(long q, long ts, int tick, int dimension,
                                         int x, int y, int z, byte[] from, byte[] to,
                                         int cause, Integer player) {
        JsonObject o = new JsonObject();
        o.addProperty("t", "be");
        o.addProperty("q", q);
        o.addProperty("ts", ts);
        o.addProperty("tick", tick);
        o.addProperty("d", dimension);
        o.addProperty("x", x);
        o.addProperty("y", y);
        o.addProperty("z", z);
        o.add("f", base64OrNull(from));
        o.add("to", base64OrNull(to));
        o.addProperty("c", cause);
        if (player != null) {
            o.addProperty("p", player);
        }
        return o;
    }

    public static JsonObject natural(int tick, long count) {
        JsonObject o = new JsonObject();
        o.addProperty("t", "nat");
        o.addProperty("tick", tick);
        o.addProperty("n", count);
        return o;
    }

    public static JsonObject rollback(long q, long ts, String rollbackId, List<String> ops) {
        JsonObject o = new JsonObject();
        o.addProperty("t", "rb");
        o.addProperty("q", q);
        o.addProperty("ts", ts);
        o.addProperty("rollback", rollbackId);
        JsonArray array = new JsonArray();
        for (String op : ops) {
            array.add(op);
        }
        o.add("ops", array);
        return o;
    }

    public static JsonObject heartbeat(long ts, int tick) {
        JsonObject o = new JsonObject();
        o.addProperty("t", "hb");
        o.addProperty("ts", ts);
        o.addProperty("tick", tick);
        return o;
    }

    public static JsonObject end(long ts, String reason) {
        JsonObject o = new JsonObject();
        o.addProperty("t", "end");
        o.addProperty("ts", ts);
        o.addProperty("reason", reason);
        return o;
    }

    public static JsonObject error(long ts, String message) {
        JsonObject o = new JsonObject();
        o.addProperty("t", "err");
        o.addProperty("ts", ts);
        o.addProperty("msg", message);
        return o;
    }

    private static com.google.gson.JsonElement base64OrNull(byte[] data) {
        if (data == null) {
            return com.google.gson.JsonNull.INSTANCE;
        }
        return new com.google.gson.JsonPrimitive(Base64.getEncoder().encodeToString(data));
    }

    public static String toJson(JsonObject object) {
        return GSON.toJson(object);
    }
}
