using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using TipCL.Core;
using TipCL.Core.Launcher;
using TipCL.Core.Launcher.Ai;
using TipCL.Core.Launcher.Rollback;
using TipCL.Core.Launcher.Rollback.Companion;

namespace TipCL.Extensions;

internal sealed partial class TimeMachineFeature : ITimeMachineFeature
{
    public bool AiNaming => RollbackOptions.FromConfig().AiNaming;
    public bool GameRunning() => TimelineTools.DefaultGameRunning();

    public PyDict RunTool(string name, PyDict args, string? instance)
        => name == "preview_undo" ? TimelineTools.PreviewUndo(args, instance)
            : (PyDict)TimelineTools.Run(name, args, instance);

    public int BeginSession(Instance instance, string gameDir, PyDict version, List<string> command,
        Action<string, long, long> progress)
        => CompanionHandshake.Begin(instance, gameDir, version, command, progress);

    public void EndSession(Instance instance, string gameDir, Action<string> log,
        Action<string, string, int> report, Func<PyDict?>? settings)
    {
        var sessions = RollbackService.EndSession(instance, gameDir, log);
        foreach (SessionRecord session in sessions)
        {
            if (session.Operations.Count == 0) continue;
#if NETFRAMEWORK
            if (AiNaming)
            {
                try
                {
                    int named = AiOperationNamer.ApplyAndSave(gameDir, session, settings?.Invoke(), log);
                    if (named > 0)
                        log(I18nCore.Tr("时光机: AI 已为") + " " + named + " " + I18nCore.Tr("个操作命名"));
                }
                catch (Exception ex) { log("[时光机] AI 命名失败，保留本地名称：" + ex.Message); }
            }
#endif
            log(I18nCore.Tr("时光机:") + " " + session.WorldName + " " + session.Operations.Count + " "
                + I18nCore.Tr("个操作") + " (" + session.ChangeCount + " " + I18nCore.Tr("块") + ")");
            report(session.WorldName, session.Id, session.Operations.Count);
        }
    }

#if NETFRAMEWORK
    public void Describe(WorldSummary s)
    {
        s.Format = WorldFormat.Probe(s.Path);
        if (s.VersionName.Length == 0) s.VersionName = s.Format.VersionName;
        s.TimeMachineGlobal = RollbackOptions.FromConfig().Enabled;
        s.TimeMachineWorld = SaveManager.IsTimeMachineEnabledFor(s.Path);
        HashSet<string> seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (string root in SaveManager.TimelineRoots(s.GameDir, s.Folder, s.WorldId))
        {
            string sessions = System.IO.Path.Combine(root, "sessions");
            if (!Directory.Exists(sessions)) continue;
            foreach (string f in Directory.EnumerateFiles(sessions, "*.json"))
            {
                if (!seen.Add(System.IO.Path.GetFileNameWithoutExtension(f))) continue;
                s.SnapshotCount++;
                long t = (File.GetLastWriteTimeUtc(f).Ticks - 621355968000000000L) / TimeSpan.TicksPerSecond;
                if (t > s.LatestSnapshotAt) s.LatestSnapshotAt = t;
            }
        }
    }

    /// <summary>手动拍一份快照（与启动前基线同一套仓库，增量复制）。返回快照 id。</summary>
    public string SnapshotNow(string gameDir, string folder, Action<string, long, long>? progress = null)
    {
        string worldDir = System.IO.Path.Combine(gameDir, "saves", folder);
        if (!Directory.Exists(worldDir)) throw new DirectoryNotFoundException(I18nCore.Tr("存档不存在") + ": " + folder);
        SaveManager.EnsureNotLocked(worldDir);
        TipCL.Core.Launcher.Rollback.Companion.WorldId.Ensure(worldDir);
        SnapshotStore store = RollbackService.StoreFor(gameDir, folder);
        _ = RollbackService.TableFor(store);
        string id = "manual-" + DateTime.Now.ToString("yyyyMMdd-HHmmss-fff", CultureInfo.InvariantCulture) + "-" + Guid.NewGuid().ToString("N");
        store.TakeSnapshot(store.WorldPath, id, store.Latest(), progress, forceRehash: true);
        return id;
    }
#else
    public void Describe(WorldSummary s) => TimelineSnapshots.Describe(s);
    public string SnapshotNow(string gameDir, string folder, Action<string, long, long>? progress)
        => TimelineSnapshots.SnapshotNow(gameDir, folder, progress);
#endif
}
