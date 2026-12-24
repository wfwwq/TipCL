using System;
using System.Collections.Generic;
using System.IO;
using TipCL.Core.Launcher;

namespace TipCL.Core.Plugins;

/// <summary>Detach only these owned directories. If the registry write fails, put them back unchanged.</summary>
internal static class PluginRemoval
{
    internal static void Commit(PluginStateStore state, string id, params string[] directories)
    {
        var moved = new List<(string original, string held)>();
        try
        {
            foreach (var dir in directories)
            {
                if (dir == null || !Directory.Exists(dir)) continue;
                string held = Path.Combine(Path.GetDirectoryName(dir), ".removing-" + Guid.NewGuid().ToString("N"));
                Directory.Move(dir, held);
                moved.Add((dir, held));
            }
            state.Remove(id);
        }
        catch (Exception original)
        {
            var failures = new List<Exception>();
            for (int i = moved.Count - 1; i >= 0; i--)
            {
                var item = moved[i];
                try { Directory.Move(item.held, item.original); }
                catch (Exception e) { failures.Add(new IOException(I18nCore.Tr("无法还原：") + item.held, e)); }
            }
            if (failures.Count != 0)
            {
                failures.Insert(0, original);
                throw new AggregateException(failures);
            }
            throw;
        }
        foreach (var item in moved) Utils.RemoveTree(item.held);
    }
}
