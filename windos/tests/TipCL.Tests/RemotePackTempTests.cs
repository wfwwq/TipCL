using System;
using System.IO;
using TipCL.Core;
using TipCL.Core.Launcher;
using Xunit;

namespace TipCL.Tests;

public sealed class RemotePackTempTests
{
    [Theory]
    [InlineData(".mrpack")]
    [InlineData(".zip")]
    public void RepeatedImportsOfOneUrlOwnSeparateTemporaryArchives(string extension)
    {
        using var home = new TestHome();
        string url = "https://example.invalid/same" + extension;

        string SelectedName()
        {
            var tracker = new DownloadTracker();
            string selected = "";
            var dm = new DownloadManager(tracker: tracker, on_progress: (_, _, _) =>
            {
                selected = tracker.Snapshot().filename;
                throw new TaskCancelled(); // Captured before any HTTP request.
            });
            Assert.Throws<TaskCancelled>(() => Modpack.InstallAuto(dm, url, new Instance()));
            Assert.Equal(extension, Path.GetExtension(selected));
            return selected;
        }

        Assert.NotEqual(SelectedName(), SelectedName());
    }
}
