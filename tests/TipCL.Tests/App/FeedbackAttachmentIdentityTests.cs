using System.Reflection;
using Avalonia.Controls;
using TipCL.App.Common;
using TipCL.App.Pages.Feedback;
using TipCL.Core.Launcher;
using Xunit;

namespace TipCL.Tests.App;

[Collection(GlobalStateCollection.Name)]
public class FeedbackAttachmentIdentityTests
{
    [Fact]
    public Task AddAttachmentsKeepsDistinctSameNamedFilesInSelectionOrder() => TestApp.RunAsync(async () =>
    {
        string previous = Utils.ROOT, root = Directory.CreateTempSubdirectory("tipcl-feedback-files-").FullName;
        Window? window = null;
        try
        {
            Utils.SetRoot(root);
            var page = new FeedbackView();
            window = new Window { Content = page }; window.Show(); page.ShellAttach(null);
            string[] files = Enumerable.Range(0, 6).Select(i =>
            {
                string dir = Directory.CreateDirectory(Path.Combine(root, $"run-{i}")).FullName;
                string file = Path.Combine(dir, "latest.log"); File.WriteAllText(file, $"log-{i}"); return file;
            }).ToArray();
            var batch = await page.AttachFilesAsync(files);
            Assert.Equal(files.Length, batch.OkCount);
            var stored = (List<string>)typeof(FeedbackView).GetField("_attachments", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(page)!;
            Assert.Equal(files.Length, stored.Distinct().Count());
            Assert.Equal("latest.log", Path.GetFileName(stored[0]));
            Assert.Equal(files.Select(File.ReadAllText), stored.Select(File.ReadAllText));
        }
        finally { window?.Close(); Utils.SetRoot(previous); Directory.Delete(root, true); }
    });

    [Fact]
    public async Task ConcurrentStashesNeverReplaceExistingOrNewAttachmentBytes()
    {
        string previous = Utils.ROOT, root = Directory.CreateTempSubdirectory("tipcl-feedback-stash-").FullName;
        try
        {
            Utils.SetRoot(root);
            string dir = Directory.CreateDirectory(Path.Combine(root, "uploads")).FullName;
            string original = Path.Combine(dir, "latest.log"); File.WriteAllText(original, "keep");
            var api = new InProcessApi();
            var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var tasks = Enumerable.Range(1, 8).Select(async i =>
            {
                await start.Task;
                return await api.CallAsync<string>("stash_upload", new { name = "latest.log", data = Convert.ToBase64String([(byte)i]) });
            }).ToArray();
            start.SetResult();
            var paths = await Task.WhenAll(tasks);
            Assert.Equal(tasks.Length, paths.Distinct().Count());
            for (int i = 0; i < paths.Length; i++)
                Assert.Equal(new byte[] { (byte)(i + 1) }, File.ReadAllBytes(paths[i]!));
            Assert.Equal("keep", File.ReadAllText(original));
        }
        finally { Utils.SetRoot(previous); Directory.Delete(root, true); }
    }
}
