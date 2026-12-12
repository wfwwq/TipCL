// 时光机界面回归：对话框能构造、来源切换按钮写 config、时间线按会话渲染 N 个操作。
// 全部走真实临时目录里的 timeline.json / changes/*.json（与产品同一套 TimelineStore），不 mock 文件系统。
// 「游戏运行中」的判定由 SavesRestore.GameRunningOverride 注入；这组用例不碰它。
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.LogicalTree;
using TipCL.App.Pages.Version;
using TipCL.App.Pages.Version.TimeMachine;
using TipCL.Core;
using TipCL.Core.Launcher;
using TipCL.Core.Launcher.Rollback;
using Xunit;

namespace TipCL.Tests.App;

[Collection(TipCL.Tests.GlobalStateCollection.Name)]
public class TimeMachineDialogTests : IDisposable
{
    private readonly string _instance = "tm-" + Guid.NewGuid().ToString("N").Substring(0, 8);
    private readonly string _gameDir;
    private readonly string _world = "TestWorld";
    private readonly object? _savedSource;

    private global::System.IDisposable? _pack;

    public TimeMachineDialogTests()
    {
        _pack = global::TipCL.Tests.ExtensionScope.Use(typeof(global::TipCL.Core.Launcher.Rollback.RollbackService).Assembly);
        _savedSource = Config.CONFIG.Get("timemachine.source");
        Config.CONFIG.Set("timemachine.source", "auto");
        _gameDir = Path.Combine(Path.GetTempPath(), "tipcl-tm-ui-" + Guid.NewGuid().ToString("N").Substring(0, 8));
        Directory.CreateDirectory(Path.Combine(_gameDir, "saves", _world, "region"));
        File.WriteAllText(Path.Combine(_gameDir, "saves", _world, "level.dat"), "fixture-level");
        SeedTimeline();
    }

    public void Dispose()
    {
        _pack?.Dispose();
        Config.CONFIG.Set("timemachine.source", _savedSource ?? "auto");
        try { Directory.Delete(_gameDir, true); } catch (Exception) { }
        try { Directory.Delete(Instances.GetInstancePath(_instance), true); } catch (Exception) { }
    }

    // ───────────────────────────── 夹具 ─────────────────────────────

    private static readonly string[] States =
    {
        "minecraft:air", "minecraft:stone", "minecraft:oak_planks", "minecraft:oak_log",
        "minecraft:glass", "minecraft:dirt", "minecraft:farmland", "minecraft:wheat",
    };

    private void SeedTimeline()
    {
        var store = new SnapshotStore(_gameDir, _world, Path.Combine(_gameDir, "saves", _world));
        Directory.CreateDirectory(store.Root);
        File.WriteAllLines(store.StatesPath, States);
        long start = DateTimeOffset.Now.AddHours(-3).ToUnixTimeSeconds();
        var session = new SessionRecord
        {
            Id = "test-session",
            WorldName = _world,
            WorldPath = Path.Combine(_gameDir, "saves", _world),
            StartedAt = start,
            EndedAt = start + 3600,
            DataVersion = 3955,
            GameVersion = "1.20.1",
            SnapshotId = "base-test",
            Analyzed = true,
            Source = SourceKind.CompanionLog,
            Health = SessionHealth.Complete,
            WorldId = "test-world",
        };

        session.Operations.Add(Op("house", "橡木小屋", BlockCategory.Building, Confidence.High,
            120, 64, -20, 129, 70, -11, 24, "Steve", start + 813));
        session.Operations.Add(Op("farm", "小麦田", BlockCategory.Farming, Confidence.High,
            133, 63, -20, 140, 64, -13, 12, "Steve", start + 2330));
        session.Operations.Add(Op("scatter", "零散改动", BlockCategory.Redstone, Confidence.Low,
            110, 65, 2, 114, 66, 6, 5, "Steve", start + 3100));
        session.Unrecorded.Add(new WorldOperation
        {
            Id = "unrecorded",
            Name = "未记录的变化",
            Category = BlockCategory.Other,
            Confidence = Confidence.Low,
            CountHint = 7,
            MinX = 100, MinY = 63, MinZ = 24, MaxX = 108, MaxY = 66, MaxZ = 31,
        });
        session.ChangeCount = session.Operations.Sum(o => o.BlockCount) + 7;
        TimelineStore.SaveFull(store, session);
    }

    private static WorldOperation Op(string id, string name, BlockCategory category, Confidence confidence,
        int minX, int minY, int minZ, int maxX, int maxY, int maxZ, int count, string player, long startMs)
    {
        var op = new WorldOperation { Id = id, Name = name, Category = category, Confidence = confidence, SessionId = "test-session" };
        for (int i = 0; i < count; i++)
        {
            int x = minX + i % (maxX - minX + 1);
            int z = minZ + i / (maxX - minX + 1) % (maxZ - minZ + 1);
            int y = minY + i % (maxY - minY + 1);
            op.Changes.Add(new BlockChange { X = x, Y = y, Z = z, Before = 0, After = 2 });
        }
        op.PlayerName = player;
        op.StartMs = startMs;
        op.EndMs = startMs + 600000;
        op.Recompute();
        return op;
    }

    private static TFind Find<TFind>(Control root, string name) where TFind : Control
        => root.GetLogicalDescendants().OfType<TFind>().First(c => c.Name == name);

    // ───────────────────────────── 用例 ─────────────────────────────

    [Fact]
    public void Dialog_Builds_And_Renders_Timeline_Operations()
    {
        TestApp.Run(() =>
        {
            var dialog = new TimeMachineDialog(_instance, "", _world, _gameDir);
            dialog.Refresh();

            Assert.NotNull(dialog.Root);
            Assert.Equal(4, dialog.RenderedOperationCount);
            Assert.Equal(4, dialog.Root.GetLogicalDescendants().OfType<CheckBox>().Count(c => c.Name?.StartsWith("TmOpCheck_") == true));
            var texts = dialog.Root.GetLogicalDescendants().OfType<TextBlock>().Select(t => t.Text).ToList();
            Assert.Contains("橡木小屋", texts);
            Assert.Contains("小麦田", texts);
            Assert.Contains("零散改动", texts);
            // 来源标签：日志会话带玩家与开始时间
            Assert.Contains(texts, t => t != null && t.StartsWith("精确记录 · Steve · ", StringComparison.Ordinal));
        });
    }

    [Fact]
    public void Source_Toggle_Writes_Config_And_Refreshes_Labels()
    {
        TestApp.Run(() =>
        {
            var dialog = new TimeMachineDialog(_instance, "", _world, _gameDir);
            dialog.Refresh();

            var snapshot = Find<ToggleButton>(dialog.Root, "TimeMachineSourceSnapshot");
            snapshot.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));

            Assert.Equal("snapshot", Py.S(Config.CONFIG.Get("timemachine.source")));
            var saved = Utils.ReadJson(Config.CONFIG_FILE) as PyDict;
            Assert.NotNull(saved);
            Assert.Equal("snapshot", Py.S(saved!.Get("timemachine.source")));

            var texts = dialog.Root.GetLogicalDescendants().OfType<TextBlock>().Select(t => t.Text).ToList();
            Assert.Contains("自动识别", texts);
            Assert.DoesNotContain(texts, t => t != null && t.StartsWith("精确记录 ·", StringComparison.Ordinal));
        });
    }

    [Fact]
    public void Companion_Toggle_Is_Disabled_With_Reason_Without_Fabric()
    {
        TestApp.Run(() =>
        {
            var dialog = new TimeMachineDialog(_instance, "", _world, _gameDir);
            dialog.Refresh();

            var companion = Find<ToggleButton>(dialog.Root, "TimeMachineSourceCompanion");
            Assert.False(companion.IsEnabled);
            string tip = ToolTip.GetTip(companion) as string ?? "";
            Assert.False(string.IsNullOrWhiteSpace(tip));
        });
    }

    [Fact]
    public void Companion_Toggle_Works_On_Fabric_And_Shows_Exact_Source()
    {
        // 假 Fabric 版本 + 伴生模组 jar：探测应放行，「精确记录」标签跟着出现。
        string instDir = Instances.GetInstancePath(_instance);
        const string version = "fabric-loader-0.16.9-1.21.1";
        var versionDir = Directory.CreateDirectory(Path.Combine(instDir, "versions", version));
        Utils.WriteJson(Path.Combine(versionDir.FullName, version + ".json"), PyDict.Of("id", version, "inheritsFrom", "1.21.1"));
        string companionDir = Path.Combine(_gameDir, "mods");
        Directory.CreateDirectory(companionDir);
        File.WriteAllText(Path.Combine(companionDir, "tipcl-companion-0.1.0.jar"), "fake");

        TestApp.Run(() =>
        {
            var dialog = new TimeMachineDialog(_instance, version, _world, _gameDir);
            dialog.Refresh();

            var companion = Find<ToggleButton>(dialog.Root, "TimeMachineSourceCompanion");
            Assert.True(companion.IsEnabled);
            companion.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));

            Assert.Equal("companion", Py.S(Config.CONFIG.Get("timemachine.source")));
            var texts = dialog.Root.GetLogicalDescendants().OfType<TextBlock>().Select(t => t.Text).ToList();
            Assert.Contains(texts, t => t != null && t.StartsWith("精确记录 · Steve · ", StringComparison.Ordinal));
        });
    }

    [Fact]
    public void Game_Running_Shows_Banner_And_Blocks_Apply()
    {
        SavesRestore.GameRunningOverride = () => true;
        try
        {
            TestApp.Run(() =>
            {
                var dialog = new TimeMachineDialog(_instance, "", _world, _gameDir);
                dialog.Refresh();

                var apply = Find<Button>(dialog.Root, "TimeMachineApplyButton");
                Assert.False(apply.IsEnabled);
                var texts = dialog.Root.GetLogicalDescendants().OfType<TextBlock>().Select(t => t.Text).ToList();
                Assert.Contains("游戏运行中，请先退出游戏", texts);
            });
        }
        finally
        {
            SavesRestore.GameRunningOverride = null;
        }
    }

    [Fact]
    public void Selecting_Operation_Enables_Apply()
    {
        TestApp.Run(() =>
        {
            var dialog = new TimeMachineDialog(_instance, "", _world, _gameDir);
            dialog.Refresh();

            var check = Find<CheckBox>(dialog.Root, "TmOpCheck_house");
            var apply = Find<Button>(dialog.Root, "TimeMachineApplyButton");
            Assert.False(apply.IsEnabled);
            check.IsChecked = true;
            Assert.True(apply.IsEnabled);
        });
    }
}
