using System;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using TipCL.Core.Launcher.Rollback.Anvil;

namespace TipCL.Core.Launcher.Rollback;

public static partial class TimelineStore
{
    // 草稿不出现在时间线；只有所有写入完成并核验后才 Upsert。
    internal static void SaveDraft(SnapshotStore store, SessionRecord session)
        => WriteSessionData(store, session, Path.Combine(store.Root, "apply-undo.json"));

    internal static void WriteSessionData(SnapshotStore store, SessionRecord session, string path)
    {
        BlockStateTable.SyncPath(store.StatesPath);
        PyDict blocks = new PyDict(), entities = new PyDict(), files = new PyDict();
        foreach (WorldOperation op in session.Operations)
        {
            blocks[op.Id] = WriteChanges(op.Changes);
            entities[op.Id] = WriteEntityChanges(op.EntityChanges);
            files[op.Id] = WriteFileChanges(op.FileChanges);
        }
        WriteDurable(path, PyDict.Of(
            "session", SessionToJson(session), "blocks", blocks, "entities", entities, "files", files));
    }

    internal static SessionRecord LoadDraft(SnapshotStore store)
        => ReadSessionData(Path.Combine(store.Root, "apply-undo.json"));

    internal static SessionRecord ReadSessionData(string path, int[]? map = null)
    {
        PyDict d = Utils.ReadJson(path) as PyDict
            ?? throw new IOException("Missing rollback undo draft");
        PyDict metadata = d.Get("session") as PyDict ?? throw new IOException("Invalid undo draft");
        SessionRecord session = SessionFromJson(metadata);
        if (metadata.Get("operations") is not IEnumerable<object> operations || operations.Any(o => o is not PyDict)
            || operations.Count() != session.Operations.Count)
            throw new IOException("Invalid undo operation list");
        if (!SnapshotStore.IsSafeId(session.Id)) throw new IOException("Invalid undo session id");
        PyDict blocks = d.Get("blocks") as PyDict ?? throw new IOException("Invalid undo blocks");
        PyDict entities = d.Get("entities") as PyDict ?? throw new IOException("Invalid undo entities");
        PyDict files = d.Get("files") as PyDict ?? throw new IOException("Invalid undo files");
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (WorldOperation op in session.Operations)
        {
            if (string.IsNullOrEmpty(op.Id) || !ids.Add(op.Id)) throw new IOException("Invalid undo operation id");
            ValidateDetailArray(blocks.Get(op.Id), new[] { "x", "y", "z", "b", "a" });
            ValidateDetailArray(entities.Get(op.Id), new[] { "cx", "cz" });
            ValidateDetailArray(files.Get(op.Id), new[] { "p", "bs", "as" });
            op.Changes = ReadChanges(blocks.Get(op.Id), map);
            op.EntityChanges = ReadEntityChanges(entities.Get(op.Id));
            op.FileChanges = ReadFileChanges(files.Get(op.Id));
            if (op.Changes.Count != op.CountHint || op.FileChanges.Count != op.FileCountHint
                || op.EntityChanges.Sum(c => c.EntityCount) != op.EntityCountHint)
                throw new IOException("Incomplete undo operation details");
        }
        return session;
    }

    private static void ValidateDetailArray(object? raw, string[] required)
    {
        if (raw is not IEnumerable<object> items) throw new IOException("Missing undo operation details");
        foreach (object item in items)
        {
            if (item is not PyDict d || required.Any(key => d.Get(key) == null))
                throw new IOException("Invalid undo operation details");
            foreach (string key in new[] { "bb", "ba" })
                if (d.Get(key) != null)
                {
                    if (d.Get(key) is not string bytes) throw new IOException("Invalid undo NBT payload");
                    try { Convert.FromBase64String(bytes); }
                    catch (FormatException ex) { throw new IOException("Invalid undo NBT payload", ex); }
                }
        }
    }

    internal static void WriteDurable(string path, PyDict data)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string tmp = path + ".tmp-" + Guid.NewGuid().ToString("N");
        try
        {
            byte[] bytes = new System.Text.UTF8Encoding(false).GetBytes(PyJson.DumpsU(data, 1));
            using (FileStream stream = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                stream.Write(bytes, 0, bytes.Length);
                stream.Flush(true);
            }
            SnapshotStore.ReplaceFile(tmp, path);
        }
        finally { if (File.Exists(tmp)) File.Delete(tmp); }
    }
}
