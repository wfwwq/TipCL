using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;

namespace TipCL.Core.Launcher;

/// <summary>外部实例只登记引用；TipCL 元数据落在自己的数据目录，不在来源目录写标记。</summary>
public static class ExternalInstances
{
    private static readonly object Gate = new object();
    private static string Store => Path.Combine(Utils.ROOT, "external-instances.json");
    public static long Revision { get; private set; }

    private static PyDict Load()
    {
        if (!File.Exists(Store)) return new PyDict();
        // 损坏时拒绝改写，不能把已有引用静默覆盖成空列表。
        SaveSafety.RejectLink(Store);
        if (new FileInfo(Store).Length > 8 << 20) throw new IOException(I18nCore.Tr("外部实例记录过大"));
        var content = File.ReadAllText(Store, Encoding.UTF8);
        using var parsed = System.Text.Json.JsonDocument.Parse(content);
        if (PyJson.Loads(content) is not PyDict rows) throw new IOException(I18nCore.Tr("外部实例记录格式不正确：") + Store);
        foreach (var (name, value) in rows)
            if (value is not PyDict row || Instances.SanitizeInstanceName(name) != name ||
                !Guid.TryParseExact(row.Get("id") as string, "N", out _) ||
                row.Get("version") is not string version || Utils.SafeVersionId(version) != version ||
                row.Get("root") is not string root || !Path.IsPathFullyQualified(root) ||
                row.Get("game_dir") is not string game || !Path.IsPathFullyQualified(game))
                throw new IOException(I18nCore.Tr("外部实例记录格式不正确：") + Store);
        return rows;
    }

    private static void Save(PyDict records)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Store));
        string temp = Store + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            var bytes = Encoding.UTF8.GetBytes(PyJson.Dumps(records, 2, ensureAscii: false));
            if (bytes.Length > 8 << 20) throw new IOException(I18nCore.Tr("外部实例记录过大"));
            SaveSafety.WriteDurable(temp, bytes);
            if (File.Exists(Store)) File.Replace(temp, Store, Store + ".bak");
            else File.Move(temp, Store);
            Revision++;
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }

    public static PyDict Find(object name)
    {
        lock (Gate) return Load().Get(Py.SS(name)) as PyDict;
    }

    public static List<string> Names()
    {
        lock (Gate) return Load().Keys.ToList();
    }

    internal static PyDict RequireLink(Instance instance)
    {
        var link = Find(instance.name);
        if (link == null || instance.ExternalId != Py.S(link.Get("id")))
            throw new InstanceError(I18nCore.Tr("外部实例关联已移除，请刷新实例库"));
        return link;
    }

    internal static string StateDirectory(Instance instance)
    {
        RequireLink(instance);
        string root = Path.Combine(Utils.ROOT, "external-instance-settings");
        SaveSafety.RejectLink(root);
        string state = Path.Combine(root, instance.ExternalId);
        SaveSafety.RejectLink(state);
        return state;
    }

    public static string Attach(LauncherCandidate source, CancellationToken cancellation = default)
    {
        string root = LauncherDiscovery.FullPath(source.Root);
        string version = Utils.SafeVersionId(source.Version);
        string game = LauncherDiscovery.FullPath(source.GameDirectory);
        cancellation.ThrowIfCancellationRequested();
        LauncherDiscovery.Identity(root, version); // Validate the whole parent chain, without installing or launching.
        LauncherDiscovery.NoLinks(game);
        if (!Directory.Exists(game)) throw new IOException(I18nCore.Tr("实际游戏目录不存在：") + game);
        lock (Gate)
        {
            PyDict rows = Load();
            foreach (var pair in rows)
                if (pair.Value is PyDict r && LauncherDiscovery.SamePath(Py.S(r.Get("root")), root)
                    && Py.S(r.Get("version")) == version)
                {
                    if (!LauncherDiscovery.SamePath(Py.S(r.Get("game_dir")), game))
                        throw new IOException(I18nCore.Tr("该版本已关联到另一运行目录，请先移除旧关联"));
                    return pair.Key;
                }
            cancellation.ThrowIfCancellationRequested();
            string name = Instances.UniqueInstanceName(source.Launcher + "-" + version);
            rows[name] = PyDict.Of("id", Guid.NewGuid().ToString("N"), "root", root, "version", version,
                "game_dir", game, "launcher", source.Launcher, "name", name, "java", Instances.JAVA_AUTO);
            Save(rows);
            return name;
        }
    }

    internal static void Detach(Instance instance)
    {
        string name = instance.name;
        lock (Gate)
        {
            RequireLink(instance);
            PyDict rows = Load();
            rows.Remove(Py.SS(name));
            Save(rows);
        }
        if (Py.S(Config.CONFIG.Get("default_instance")) == Py.S(name))
        {
            Config.CONFIG.Set("default_instance", "");
            Config.CONFIG.Save();
        }
    }

    internal static void Rename(Instance instance, string newName)
    {
        string name = instance.name;
        if (newName == name) return;
        if (Instances.SanitizeInstanceName(newName) != newName || Instances.ListInstances().Contains(newName)
            || LocalFs.Exists(Path.Combine(Instances.RootDir(), newName)))
            throw new InstanceError(I18nCore.Tr("实例名称无效或已存在"));
        lock (Gate)
        {
            RequireLink(instance);
            PyDict rows = Load();
            PyDict row = rows.Get(name) as PyDict ?? throw new InstanceError(I18nCore.Tr("关联已不存在"));
            rows.Remove(name);
            row["name"] = newName;
            rows[newName] = row;
            Save(rows);
        }
        if (Py.S(Config.CONFIG.Get("default_instance")) == name)
        {
            Config.CONFIG.Set("default_instance", newName);
            Config.CONFIG.Save();
        }
    }

    internal static void SetMeta(Instance instance, string key, object value)
    {
        string name = instance.name;
        // 来源路径只能通过重新识别后接入，不能经元数据编辑改变。
        if (new[] { "root", "version", "game_dir", "id", "name", "launcher" }.Contains(key))
            throw new InstanceError(I18nCore.Tr("不能修改外部实例的来源路径"));
        lock (Gate)
        {
            RequireLink(instance);
            PyDict rows = Load();
            var row = rows.Get(name) as PyDict ?? throw new InstanceError(I18nCore.Tr("关联已不存在"));
            row[key] = value;
            Save(rows);
        }
    }

    public static string GameDirectory(Instance instance, object version)
    {
        var row = RequireLink(instance);
        if (Py.S(row.Get("version")) != Py.S(version))
            throw new InstanceError(I18nCore.Tr("该版本不属于当前外部实例"));
        string path = Py.S(row.Get("game_dir"));
        LauncherDiscovery.NoLinks(path);
        LauncherDiscovery.NoLinks(instance.path);
        if (!Directory.Exists(instance.path) || !Directory.Exists(path))
            throw new DirectoryNotFoundException(I18nCore.Tr("原启动器目录已移动或磁盘未连接，请重新定位：") + path);
        return path;
    }

    public static void RequireManaged(Instance instance)
    {
        if (instance?.IsExternal == true)
            throw new InstanceError(I18nCore.Tr("这是直接使用原目录的实例。请在原启动器中修改版本，或在 TipCL 中移除关联；不会删除原文件。"));
    }
}
