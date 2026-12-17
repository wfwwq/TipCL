using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using TipCL.Core.Launcher;

namespace TipCL.Core.Plugins;

// An extension may propose a fixed catalog release or a specific client inside
// its own ZIP. It cannot borrow the application's arbitrary-file picker.
internal sealed class PluginPackInstall
{
    private readonly string name, source, directory, archive, digest, member;
    private readonly string root = Instances.RootDir();
    private readonly Instance target;
    private readonly PyDict options;
    private readonly CompositionHost host;
    private readonly long epoch;
    internal readonly string Prompt;

    internal PluginPackInstall(PluginDirs dirs, string caller, PyDict input)
    {
        static PluginRpcException Invalid() => new PluginRpcException("invalid_args", "请选择明确的整合包版本、实例或完整客户端。");
        static bool Token(string text) => Regex.IsMatch(text, @"\A[A-Za-z0-9_-][A-Za-z0-9._+-]{0,119}\z") && !text.Contains("..");
        static bool Number(string text) => long.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out long id) && id > 0;
        if (input.Keys.Any(k => k is not ("name" or "source" or "extra"))
            || input.Get("extra") is not PyDict extra || input.Get("name") is not string requested
            || !Plain(requested) || input.Get("source") is not string catalog)
            throw Invalid();
        name = requested;
        source = catalog.ToLowerInvariant();

        if (source == "本地")
        {
            if (extra.Keys.Any(k => k is not ("path" or "client_member")) ||
                extra.Get("path") is not string leaf || !Plain(leaf) || !leaf.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)
                || extra.Get("client_member") is not string selected || selected.Length == 0
                || selected.Any(c => char.IsControl(c) || char.GetUnicodeCategory(c) == UnicodeCategory.Format)
                || FullClientArchive.SuggestName(name) != name)
                throw Invalid();
            member = selected;
            target = new Instance("");
            directory = dirs.DataDir(caller);
            archive = Path.GetFullPath(Path.Combine(directory, leaf));
            if (Path.GetDirectoryName(archive) != directory || !OwnFile()) throw Invalid();
            using var held = File.OpenRead(archive);
            var choice = FullClientArchive.Probe(archive).SingleOrDefault(c => c.Member == member);
            if (choice == null) throw Invalid();
            digest = Utils.Sha256File(archive);
            Prompt = $"{FullClientArchive.Warning}\n新实例：{name}\n扩展数据：{leaf}\n版本：{choice.Version}\n成员：{member}\nSHA-256：{digest}";
            return;
        }

        if (extra.Get("instance") is not string instance || !Plain(instance)) throw Invalid();
        target = GameInstall.InstallTarget(instance);
        if (source == "modrinth" && extra.Keys.All(k => k is "slug" or "version_id" or "instance")
            && extra.Get("slug") is string slug && Token(slug) && extra.Get("version_id") is string release && Token(release))
            options = PyDict.Of("slug", slug, "version_id", release);
        else if (source == "curseforge" && extra.Keys.All(k => k is "id" or "file_id" or "instance")
            && Number(Py.S(extra.Get("id"))) && Number(Py.S(extra.Get("file_id"))))
            options = PyDict.Of("id", Py.S(extra.Get("id")), "file_id", Py.S(extra.Get("file_id")));
        else throw Invalid();

        host = CompositionHost.Current;
        epoch = host.LoaderEpoch;
        Prompt = $"整合包：{name}\n安装到实例：{target.name}\n来源：{source}\n项目与版本：{PyJson.Dumps(options)}\n整合包会向该实例写入游戏文件和模组。";
    }

    private static bool Plain(string text) => text.Length is > 0 and <= 200 && text == text.Trim() && text != "."
        && !text.Contains("..") && !text.EndsWith(".", StringComparison.Ordinal)
        && !text.Any(c => c is '/' or '\\' or ':' || char.IsControl(c) || char.GetUnicodeCategory(c) == UnicodeCategory.Format);

    private bool OwnFile() => File.Exists(archive)
        && (File.GetAttributes(Path.GetDirectoryName(directory)) & FileAttributes.ReparsePoint) == 0
        && (File.GetAttributes(directory) & FileAttributes.ReparsePoint) == 0
        && (File.GetAttributes(archive) & FileAttributes.ReparsePoint) == 0;

    internal string Start(BackendApi api, Func<bool> authorized)
    {
        bool Current() => authorized() && Instances.RootDir() == root && (host == null
            ? !LocalFs.Exists(Path.Combine(target.path, name))
            : CompositionHost.Current == host && host.LoaderEpoch == epoch && !host.Pending.Contains(LoaderChoicePlan.Capability));
        if (!Current()) throw new PluginRpcException("permission_denied", "安装授权已变化，请重新确认。");
        var confirmed = GameInstall.RecheckTarget(target);
        FileStream held = null;
        try
        {
            if (archive != null)
            {
                if (!OwnFile() || FullClientArchive.SuggestName(name) != name) throw new PluginRpcException("invalid_args", FullClientArchive.Changed);
                held = File.OpenRead(archive);
                if (Utils.Sha256File(archive) != digest || !Current()) throw new PluginRpcException("invalid_args", FullClientArchive.Changed);
            }
            // FileShare.Read keeps the verified file locked through the Windows import.
            // StartTask transfers ownership to its worker only when the thread starts.
            return api.StartTask("安装整合包 " + name, ctx =>
            {
                using var guard = held;
                var dm = api._dm(ctx);
                dm.cancel = () => ctx.Cancelled || !Current();
                if (dm.cancel()) throw new TaskCancelled();
                if (archive != null)
                {
                    var pack = FullClientArchive.TryImport(archive, member, name, dm.on_progress, dm.cancel);
                    return FullClientArchive.Summary(pack);
                }
                api._install_modpack_online(ctx, dm, GameInstall.RecheckTarget(confirmed), name, source, options, source);
                return null;
            });
        }
        catch { held?.Dispose(); throw; }
    }
}
