using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using TipCL.App.Common;
using TipCL.App.Pages.Layout;
using TipCL.App.Pages.Version.TimeMachine;
using TipCL.App.Ui;
using TipCL.Core;
using TipCL.Core.Launcher;
using TipCL.Core.Launcher.Rollback;
using TipCL.Core.Plugins;
using UiClass = TipCL.App.Ui.Ui;
using PluginFacade = TipCL.App.Common.Plugins.PluginRuntime;

using TipCL.App.Pages.Version;

namespace TipCL.Extensions;

internal sealed class TimeMachineUi : ITimeMachineUi
{
    public Task ShowAsync(string instance, string version, string name, Window? owner)
        => TimeMachineDialog.ShowAsync(instance, version, name, owner);

    public Control Bar(Func<Task> refresh)
    {
        var toggle = UiClass.Switch(RollbackOptions.FromConfig().Enabled);
        toggle.Name = "TimeMachineEnabled";
        toggle.Click += (_, _) => _ = SaveManagerDialog.Run(async () =>
        {
            Config.CONFIG.Set("timemachine.enabled", toggle.IsChecked == true);
            Config.CONFIG.Save();
            await refresh();
        }, I18nCore.Tr("保存失败"));
        return UiClass.H(8, UiClass.Txt(I18nCore.Tr("时光机"), 13, bold: true).VCenter(), toggle);
    }

    public Control Card(SaveGroup g, WorldSummary s, Func<Task> ShowDetailAsync, Window? _owner,
        Func<bool> isCurrent, Func<Func<Task>, string?, Task> RunAction)
    {
        var sw = UiClass.Switch(s.TimeMachineWorld);
        sw.Name = "SaveTimeMachineSwitch";
        sw.IsEnabled = !s.Locked && !WorldLocks.IsBusy(s.Path);
        sw.Click += (_, _) =>
        {
            bool on = sw.IsChecked == true;
            _ = RunAction(async () =>
            {
                try { await Task.Run(() => SaveManager.SetTimeMachineEnabled(s.Path, on)); }
                catch { sw.IsChecked = s.TimeMachineWorld; throw; }
                ToastHost.Show(on ? I18nCore.Tr("已开启这个世界的时光机") : I18nCore.Tr("已关闭这个世界的时光机"), s.DisplayName, ToastKind.Success);
                await ShowDetailAsync();
            }, I18nCore.Tr("保存失败"));
        };
        var title = UiClass.G(null, "*,Auto");
        title.Add(UiClass.Txt(I18nCore.Tr("时光机"), 13, bold: true).VCenter(), 0, 0);
        title.Add(UiClass.H(6, UiClass.Small(I18nCore.Tr("记录这个世界")).VCenter(), sw.VCenter()), 0, 1);

        string support = s.Format.Support switch
        {
            TimeMachineSupport.Full => I18nCore.Tr("完整支持"),
            TimeMachineSupport.Blocks => I18nCore.Tr("仅方块"),
            _ => I18nCore.Tr("仅整档快照"),
        };
        var lines = UiClass.V(4);
        if (!s.TimeMachineGlobal) lines.Children.Add(UiClass.Small(I18nCore.Tr("全局时光机已关闭（设置 → 时光机），这里的开关在全局开启后生效")).Wrap());
        string snaps = s.SnapshotCount > 0
            ? I18nCore.Tr("{n} 份快照 · 最近 {time}").Replace("{n}", s.SnapshotCount.ToString(CultureInfo.InvariantCulture)).Replace("{time}", SaveManagerDialog.FormatTime(s.LatestSnapshotAt * 1000))
            : I18nCore.Tr("还没有快照；开着时光机启动一次游戏，或点「立即快照」");
        lines.Children.Add(UiClass.H(6, UiClass.Tag(support), UiClass.Small(snaps).VCenter()));
        if (s.Format.Note.Length > 0) lines.Children.Add(UiClass.Small(s.Format.Note).Wrap());
        // 时光机正在用这个世界（整理上一局的时间线 / 回滚）：写操作会被拒绝，提前说清楚
        if (WorldLocks.IsBusy(s.Path))
            lines.Children.Add(UiClass.Txt(TimeMachineText.BusyTitle(WorldLocks.BusyPurpose(s.Path)), 12, false, "B.Info").Wrap());
        // 「精确记录」能不能用：按这个世界所在版本如实探测（与时光机对话框同一个 TimeMachineSource.ProbeCompanion）
        var exact = UiClass.Small("").Wrap();
        exact.Name = "SaveTimeMachineExact";
        lines.Children.Add(exact);
        _ = SaveManagerDialog.Run(async () =>
        {
            var availability = await Task.Run(() =>
                TimeMachineSource.ProbeCompanion(new Instance(g.Instance), g.VersionId, s.Path));
            if (!isCurrent()) return;
            exact.Text = (availability.Available ? I18nCore.Tr("精确记录可用：") : I18nCore.Tr("精确记录不可用：")) + availability.Reason;
        }, I18nCore.Tr("读取失败"));

        var open = UiClass.Btn(I18nCore.Tr("打开时间线"), BtnKind.Primary);
        open.Name = "OpenTimeMachine";
        open.IsEnabled = s.Format.Support != TimeMachineSupport.Snapshot || s.SnapshotCount > 0;
        open.Click += (_, _) => _ = SaveManagerDialog.Run(() => TimeMachineDialog.ShowAsync(g.Instance, g.VersionId, s.Folder, _owner), I18nCore.Tr("时光机打开失败"));
        var snap = UiClass.Btn(I18nCore.Tr("立即快照"), BtnKind.Chip);
        snap.IsEnabled = !s.Locked && !WorldLocks.IsBusy(s.Path);
        snap.Click += (_, _) => _ = RunAction(async () =>
        {
            snap.IsEnabled = false;
            try
            {
                string id = await Task.Run(() => SaveManager.SnapshotNow(g.GameDir, s.Folder));
                ToastHost.Show(I18nCore.Tr("快照已保存"), id, ToastKind.Success);
            }
            finally
            {
                snap.IsEnabled = true;
            }
            await ShowDetailAsync();
        }, I18nCore.Tr("快照失败"));
        return UiClass.V(8, title, lines, UiClass.H(8, open, snap));
    }

    // ———————— 时光机假时间线 ————————

    private static readonly string[] TmStates =
    {
        "minecraft:air", "minecraft:stone", "minecraft:oak_planks", "minecraft:oak_log",
        "minecraft:glass", "minecraft:dirt", "minecraft:farmland", "minecraft:wheat",
        "minecraft:grass_block", "minecraft:cobblestone", "minecraft:oak_stairs", "minecraft:torch",
        "minecraft:iron_block", "minecraft:redstone_wire", "minecraft:short_grass",
    };

    private const int Air = 0, Stone = 1, Planks = 2, Log = 3, Glass = 4, Farmland = 6, Wheat = 7;
    private const int Grass = 8, Cobble = 9, Stairs = 10, Torch = 11, Iron = 12, Dust = 13;

    /// <summary>给第一个世界造「12/03 建房子 + 农田 / 12/02 挖掘 / 12/01 回滚」三段会话。</summary>
    public void SeedDemo(string game, string world, string mc, DateTimeOffset now)
    {
        string worldDir = Path.Combine(game, "saves", world);
        var store = new SnapshotStore(game, world, worldDir);
        Directory.CreateDirectory(store.Root);
        File.WriteAllLines(store.StatesPath, TmStates);

        DateTimeOffset day1 = now.AddDays(-1).Date.AddHours(13).AddMinutes(50);
        DateTimeOffset day2 = now.AddDays(-2).Date.AddHours(20).AddMinutes(15);
        DateTimeOffset day3 = now.AddDays(-3).Date.AddHours(19).AddMinutes(5);
        const string player = "Steve";

        SessionRecord houseSession = NewSession("20261203-135000", world, worldDir, day1, day1.AddMinutes(90), mc,
            SourceKind.CompanionLog, SessionHealth.Complete);
        houseSession.Operations.Add(House(player, day1));
        houseSession.Operations.Add(Farm(player, day1));
        houseSession.Operations.Add(Scatter(player, day1));
        houseSession.Unrecorded.Add(new WorldOperation
        {
            Id = "s1-unrecorded", Name = "未记录的变化", Category = BlockCategory.Other,
            Confidence = Confidence.Low, CountHint = 7, MinX = 100, MinY = 63, MinZ = 24, MaxX = 108, MaxY = 66, MaxZ = 31,
        });
        houseSession.ChangeCount = houseSession.Operations.Sum(o => o.BlockCount) + 7;
        houseSession.NaturalCount = 12;
        TimelineStore.SaveFull(store, houseSession);

        SessionRecord mineSession = NewSession("20261202-201500", world, worldDir, day2, day2.AddMinutes(85), mc,
            SourceKind.SnapshotDiff, SessionHealth.Unverified);
        mineSession.Operations.Add(Dig(day2));
        mineSession.Operations.Add(Basement(day2));
        mineSession.ChangeCount = mineSession.Operations.Sum(o => o.BlockCount);
        mineSession.NaturalCount = 40;
        TimelineStore.SaveFull(store, mineSession);

        SessionRecord undoSession = NewSession("20261201-190500", world, worldDir, day3, day3.AddMinutes(20), mc,
            SourceKind.SnapshotDiff, SessionHealth.Unverified);
        undoSession.IsRollback = true;
        undoSession.RollbackOf = "s1-house";
        undoSession.Note = "这次回滚自身，可撤销";
        undoSession.Operations.Add(new WorldOperation
        {
            Id = "s3-undo-house", Name = "回滚 · 橡木小屋", Category = BlockCategory.Building,
            Confidence = Confidence.Medium, CountHint = 412,
            MinX = 120, MinY = 64, MinZ = -20, MaxX = 129, MaxY = 74, MaxZ = -11,
        });
        undoSession.ChangeCount = 412;
        TimelineStore.SaveFull(store, undoSession);
    }

    private static SessionRecord NewSession(string id, string world, string worldDir, DateTimeOffset start, DateTimeOffset end,
        string mc, SourceKind source, SessionHealth health) => new()
    {
        Id = id,
        WorldName = world,
        WorldPath = worldDir,
        StartedAt = start.ToUnixTimeSeconds(),
        EndedAt = end.ToUnixTimeSeconds(),
        DataVersion = 3955,
        GameVersion = mc,
        SnapshotId = "base-" + id,
        Analyzed = true,
        Source = source,
        Health = health,
        WorldId = "fixture-" + world,
    };

    private static WorldOperation House(string player, DateTimeOffset start)
    {
        var op = new WorldOperation { Id = "s1-house", Name = "橡木小屋", Category = BlockCategory.Building };
        for (int x = 120; x <= 129; x++)
        {
            for (int z = -20; z <= -11; z++)
            {
                Add(op, x, 64, z, Stone, Planks);
                bool edge = x == 120 || x == 129 || z == -20 || z == -11;
                if (edge)
                {
                    for (int y = 65; y <= 69; y++) Add(op, x, y, z, Air, y == 67 || y == 68 ? Glass : Log);
                }
                int lift = Math.Abs(x - 124) + Math.Abs(z + 15);
                int roofY = Math.Clamp(70 + lift / 4, 70, 74);
                Add(op, x, roofY, z, Air, roofY % 2 == 0 ? Planks : Stairs);
            }
        }
        Add(op, 124, 65, -20, Air, Planks);
        Add(op, 124, 66, -20, Air, Planks);
        op.SessionId = "20261203-135000";
        op.Source = SourceKind.CompanionLog;
        op.Confidence = Confidence.High;
        op.PlayerName = player;
        op.StartMs = start.AddMinutes(13).ToUnixTimeMilliseconds();
        op.EndMs = op.StartMs + 1800000;
        op.Recompute();
        op.Kind = OperationKind.Build;
        return op;
    }

    private static WorldOperation Farm(string player, DateTimeOffset start)
    {
        var op = new WorldOperation { Id = "s1-farm", Name = "小麦田", Category = BlockCategory.Farming };
        for (int x = 133; x <= 140; x++)
        {
            for (int z = -20; z <= -13; z++)
            {
                Add(op, x, 63, z, Grass, Farmland);
                if ((x + z) % 2 == 0) Add(op, x, 64, z, Air, Wheat);
            }
        }
        Add(op, 141, 63, -16, Air, Torch);
        Add(op, 141, 64, -16, Air, Torch);
        op.SessionId = "20261203-135000";
        op.Source = SourceKind.CompanionLog;
        op.Confidence = Confidence.High;
        op.PlayerName = player;
        op.StartMs = start.AddMinutes(51).ToUnixTimeMilliseconds();
        op.EndMs = op.StartMs + 900000;
        op.Recompute();
        op.Kind = OperationKind.Farm;
        return op;
    }

    private static WorldOperation Scatter(string player, DateTimeOffset start)
    {
        var op = new WorldOperation { Id = "s1-scatter", Name = "零散改动", Category = BlockCategory.Redstone };
        int[,] spots =
        {
            { 110, 65, 2 }, { 111, 65, 2 }, { 112, 65, 2 }, { 113, 66, 2 }, { 114, 66, 2 },
            { 115, 66, 2 }, { 116, 65, 4 }, { 117, 65, 4 }, { 118, 65, 4 }, { 119, 66, 4 },
            { 120, 66, 4 }, { 121, 65, 12 }, { 122, 65, 12 }, { 123, 65, 12 }, { 124, 65, 12 },
            { 125, 65, 12 }, { 126, 66, 12 }, { 127, 66, 12 }, { 128, 66, 12 }, { 129, 65, 13 },
            { 130, 65, 13 }, { 131, 65, 13 }, { 132, 65, 13 },
        };
        for (int i = 0; i < spots.GetLength(0); i++)
        {
            Add(op, spots[i, 0], spots[i, 1], spots[i, 2], Air, i % 3 == 0 ? Dust : i % 3 == 1 ? Iron : Planks);
        }
        op.SessionId = "20261203-135000";
        op.Source = SourceKind.CompanionLog;
        op.Confidence = Confidence.Low;
        op.PlayerName = player;
        op.StartMs = start.AddMinutes(72).ToUnixTimeMilliseconds();
        op.EndMs = op.StartMs + 300000;
        op.Recompute();
        op.Kind = OperationKind.Scattered;
        return op;
    }

    private static WorldOperation Dig(DateTimeOffset start)
    {
        var op = new WorldOperation { Id = "s2-dig", Name = "挖掘", Category = BlockCategory.Terrain };
        // 31×21 的矿坑，挖掉顶部两层并往中间再深一格：俯视能看出阶梯状的高度差。
        for (int x = -45; x <= -15; x++)
        {
            for (int z = 35; z <= 55; z++)
            {
                Add(op, x, 61, z, Stone, Air);
                Add(op, x, 60, z, Stone, Air);
                if (Math.Abs(x + 30) < 4 && Math.Abs(z - 45) < 4) Add(op, x, 59, z, Stone, Air);
            }
        }
        op.SessionId = "20261202-201500";
        op.Source = SourceKind.SnapshotDiff;
        op.Confidence = Confidence.Medium;
        op.Recompute();
        op.Kind = OperationKind.Dig;
        return op;
    }

    private static WorldOperation Basement(DateTimeOffset start)
    {
        var op = new WorldOperation { Id = "s2-basement", Name = "地下室", Category = BlockCategory.Building };
        for (int x = 136; x <= 150; x++)
        {
            for (int z = -34; z <= -24; z++)
            {
                Add(op, x, 60, z, Stone, Cobble);
                bool edge = x == 136 || x == 150 || z == -34 || z == -24;
                if (edge)
                {
                    for (int y = 61; y <= 64; y++) Add(op, x, y, z, Stone, Cobble);
                }
            }
        }
        op.SessionId = "20261202-201500";
        op.Source = SourceKind.SnapshotDiff;
        op.Confidence = Confidence.Medium;
        op.Recompute();
        op.Kind = OperationKind.Build;
        return op;
    }

    private static void Add(WorldOperation op, int x, int y, int z, int before, int after)
        => op.Changes.Add(new BlockChange { X = x, Y = y, Z = z, Before = before, After = after });
}
