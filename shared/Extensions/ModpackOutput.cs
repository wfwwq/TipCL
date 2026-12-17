using System;
using System.IO;
using System.IO.Compression;
using System.Threading;
using TipCL.Core.Plugins;

namespace TipCL.Core.Launcher;

/// <summary>Snapshot overwrite intent before planning. A newly appearing archive is never an overwrite target.</summary>
internal sealed class ModpackOutput
{
    private readonly string _target;
    private readonly bool _replace;

    internal ModpackOutput(string path, bool overwrite)
    {
        _target = PPath.Abs(path);
        _replace = File.Exists(_target);
        if (_replace && !overwrite) throw Conflict(_target);
    }

    internal static ModpackError PolicyChanged() =>
        new(I18nCore.Tr("整合包导出规则已更改，未写入文件；请重新预览并确认。"));

    private static FileExistsError Conflict(string destination) =>
        new(I18nCore.Tr("目标文件已存在,不覆盖:{path}").Replace("{path}", destination));

    internal static void Publish(string temp, string destination, bool replace)
    {
        if (replace) { File.Replace(temp, destination, null); return; }
        try { File.Move(temp, destination); }
        catch (IOException) when (File.Exists(destination)) { throw Conflict(destination); }
    }

    internal void Write(CompositionHost host, long policyEpoch, Action<ZipArchive> write, CancellationToken cancellation = default)
    {
        string folder = Path.GetDirectoryName(_target)!;
        Directory.CreateDirectory(folder);
        string temp = Path.Combine(folder, ".tipcl-" + Guid.NewGuid().ToString("N") + ".part");
        // Establish ownership before installing the cleanup handler.
        var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None);
        try
        {
            using (stream)
            using (var zip = new ZipArchive(stream, ZipArchiveMode.Create))
                write(zip);
            host.PublishModpack(policyEpoch, temp, _target, _replace, cancellation);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }
}
