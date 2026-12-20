using System.Reflection;
using Avalonia.Controls;
using Avalonia.Platform.Storage;
using TipCL.App.Common;
using Xunit;

namespace TipCL.Tests.App;

[Collection("TipCL 真机交互回归")]
public sealed class StoragePickerPathTests
{
    [Theory]
    [InlineData("open")]
    [InlineData("multi")]
    [InlineData("save")]
    [InlineData("folder")]
    public Task PathOnlyPickerDoesNotReturnVirtualItemAsALocalFile(string picker) => TestApp.RunAsync(async () =>
    {
        var previous = Dlg.Owner;
        var owner = new Window();
        try
        {
            Dlg.Owner = owner;
            owner.Show();
            var virtualUri = new Uri("album://spring/Travel/photo.png");
            var localUri = new Uri(Path.Combine(Path.GetTempPath(), "Spring photo.png"));
            var virtualFile = Item<IStorageFile>(virtualUri);
            var localFile = Item<IStorageFile>(localUri);
            foreach (bool local in new[] { false, true })
            {
                var file = local ? localFile : virtualFile;
                var folder = Item<IStorageFolder>(local ? localUri : virtualUri);
                var provider = Stub.Create<IStorageProvider>(method => method.Name switch
                {
                    nameof(IStorageProvider.OpenFilePickerAsync) => Task.FromResult<IReadOnlyList<IStorageFile>>(
                        picker == "multi" ? new[] { virtualFile, localFile } : new[] { file }),
                    nameof(IStorageProvider.SaveFilePickerAsync) => Task.FromResult<IStorageFile?>(file),
                    nameof(IStorageProvider.OpenFolderPickerAsync) => Task.FromResult<IReadOnlyList<IStorageFolder>>(new[] { folder }),
                    _ => throw new NotSupportedException(method.Name)
                });
                // Inject only into this temporary headless window; never replace a process-wide service.
                var field = Assert.IsAssignableFrom<FieldInfo>(typeof(TopLevel).GetField("_storageProvider",
                    BindingFlags.NonPublic | BindingFlags.Instance));
                field.SetValue(owner, provider);
                if (picker == "multi") { Assert.Equal(new[] { localUri.LocalPath }, await Dlg.PickFiles()); break; }
                string? result = picker switch
                {
                    "open" => await Dlg.PickFile(),
                    "save" => await Dlg.SaveFile("Save", "photo.png"),
                    _ => await Dlg.PickFolder(),
                };
                Assert.Equal(local ? localUri.LocalPath : null, result);
            }
        }
        finally { owner.Close(); Dlg.Owner = previous; }
    });

    private static T Item<T>(Uri uri) where T : class, IStorageItem =>
        Stub.Create<T>(m => m.Name == "get_Path" ? uri : throw new NotSupportedException(m.Name));

    public class Stub : DispatchProxy
    {
        private Func<MethodInfo, object?> _invoke = _ => null;
        public static T Create<T>(Func<MethodInfo, object?> invoke) where T : class
        {
            var item = Create<T, Stub>();
            Assert.IsAssignableFrom<Stub>(item)._invoke = invoke;
            return item;
        }
        protected override object? Invoke(MethodInfo? method, object?[]? args) => _invoke(method ?? throw new InvalidOperationException("Missing picker method."));
    }
}
