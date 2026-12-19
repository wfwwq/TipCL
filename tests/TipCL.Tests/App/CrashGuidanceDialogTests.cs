using System;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.LogicalTree;
using TipCL.App.Common;
using TipCL.App.Pages.Feedback;
using TipCL.Core;
using TipCL.Core.Launcher;
using Xunit;

namespace TipCL.Tests.App;

[Collection(GlobalStateCollection.Name)]
public sealed class CrashGuidanceDialogTests
{
    [Fact]
    public Task AvaloniaDistinguishesManualGuidanceFromRepairs() => TestApp.RunAsync(async () =>
    {
        var report = PyDict.Of("title", "Synthetic crash metadata", "actions", Py.L(
            PyDict.Of("id", "repair_version", "label", "legacy direct repair"),
            PyDict.Of("id", "need_java", "label", "legacy direct download", "major", 11L),
            PyDict.Of("id", "need_java", "label", "legacy unspecified Java"),
            PyDict.Of("id", "open_gpu_hint", "label", "Synthetic driver help"),
            PyDict.Of("id", "bump_memory", "label", "Synthetic direct action")));

        var previous = Dlg.Owner;
        var owner = new Window();
        try
        {
            owner.Show();
            Dlg.Owner = owner;
            var choice = CrashUi.ShowAsync(report);
            var dialog = Assert.Single(owner.OwnedWindows);
            var actions = Assert.Single(dialog.GetLogicalDescendants().OfType<WrapPanel>());
            Assert.Equal(new[]
            {
                $"{I18nCore.Tr("查看")}: {I18nCore.Tr("修复版本")}",
                $"{I18nCore.Tr("查看")}: {I18nCore.Tr("下载 Java")} 11",
                $"{I18nCore.Tr("查看")}: {I18nCore.Tr("下载 Java")} 17",
                "Synthetic driver help",
                "Synthetic direct action",
            }, actions.Children.OfType<Button>().Take(5).Select(button => Assert.IsType<TextBlock>(button.Content).Text));

            // Do not click any action or use a real crash report, logs, Java, or game installation.
            dialog.Close();
            Assert.False(await choice.WaitAsync(TimeSpan.FromSeconds(5)));
        }
        finally
        {
            foreach (var dialog in owner.OwnedWindows.ToArray()) dialog.Close();
            owner.Close();
            Dlg.Owner = previous;
        }
    });
}
