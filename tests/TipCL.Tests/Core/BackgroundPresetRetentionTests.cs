using TipCL.Core;
using TipCL.Core.Launcher.Ai;
using Xunit;

namespace TipCL.Tests.Core;

[Collection(GlobalStateCollection.Name)]
public sealed class BackgroundPresetRetentionTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void FullArchivePresetsKeepTheOldestActiveChatUnlessOpened(bool open)
    {
        string? previousStore = Store.StoreFileOverride;
        var folder = Directory.CreateTempSubdirectory("tipcl-background-preset-");
        try
        {
            Store.StoreFileOverride = Path.Combine(folder.FullName, "chats.json");
            string prefix = Guid.NewGuid().ToString("N");
            string Id(int n) => prefix + n;
            int last = Store.MaxChats - 1;
            string previousActive = Id(last);
            List<object> rows = Enumerable.Range(0, Store.MaxChats).Select(i => (object)PyDict.Of(
                "id", Id(i), "title", $"Synthetic row {i}", "updated", 123L, "messages", new List<object>(),
                "preset", i == last ? "plugin:old/preset" : "", "view", i == last ? "previous-view" : "")).ToList();
            Store.Save(PyDict.Of("active_id", previousActive, "chats", rows));

            var added = Store.NewChat(Store.Load(), open, "plugin:local/preset", "reading", "Synthetic preset");
            var persisted = Store.Load();
            string addedId = Py.S(added.Get("id"));
            Assert.Equal(open ? addedId : previousActive, persisted.Get("active_id"));
            var addedRow = Store.GetChat(persisted, addedId)!;
            Assert.Equal("plugin:local/preset", addedRow.Get("preset"));
            Assert.Equal("reading", addedRow.Get("view"));
            Assert.Equal("Synthetic preset", addedRow.Get("title"));
            Assert.Empty(Py.ListOr(addedRow.Get("messages")));

            int evicted = open ? last : last - 1;
            Assert.Equal(new[] { addedId }.Concat(Enumerable.Range(0, Store.MaxChats).Where(i => i != evicted).Select(Id)),
                Py.ListOr(persisted.Get("chats")).OfType<PyDict>().Select(row => Py.S(row.Get("id"))));
            if (!open)
            {
                var held = Store.GetChat(persisted, previousActive)!;
                Assert.Equal("plugin:old/preset", held.Get("preset"));
                Assert.Equal("previous-view", held.Get("view"));
                Assert.Empty(Py.ListOr(held.Get("messages")));
            }
        }
        finally
        {
            Store.StoreFileOverride = previousStore;
            folder.Delete(true);
        }
    }
}
