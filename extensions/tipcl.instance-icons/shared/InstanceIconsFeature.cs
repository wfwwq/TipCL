using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using TipCL.Core.Launcher;
using TipCL.Core.Plugins;
using TipCL.ExtensionUi;
#if NETFRAMEWORK
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using Child = System.Windows.UIElement;
using Dlg = TipCL.Services.Dlg;
#else
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Child = Avalonia.Controls.Control;
using Dlg = TipCL.App.Common.Dlg;
#endif

namespace TipCL.Extensions;

public sealed class InstanceIconsFeature : IInstanceIcons
{
    private static readonly SemaphoreSlim Workers = new SemaphoreSlim(2);
    // A slow decode must not overwrite a subsequent reset or a newer selection.
    private static readonly SemaphoreSlim Edits = new SemaphoreSlim(1);
    private static bool Active => ExtensionPacks.IsEnabled(ExtensionPacks.InstanceIcons);

    // One window can close while its dispatcher still has a render pending. Never
    // tie the shared I/O permits to that dispatcher. Only the callers below resume
    // on the UI context, after the worker has already returned its permit.
    private static async Task<T> WorkAsync<T>(SemaphoreSlim gate, Func<T> work, CancellationToken token = default)
    {
        await gate.WaitAsync(token).ConfigureAwait(false);
        try { return await Task.Run(work, token).ConfigureAwait(false); }
        finally { gate.Release(); }
    }

    IDisposable IInstanceIcons.Bind(Border target, string name, string path) => new Slot(target, name, path);

    void IInstanceIcons.AppendMenu(ContextMenu menu, string name, string path, Action<Func<Task>> run, Action changed)
    {
        long generation = InstanceIcons.Generation;
        void Add(string label, bool reset)
        {
            var item = new MenuItem { Header = label };
            item.Click += (_, _) => run(async () =>
            {
                if (!Active || generation != InstanceIcons.Generation) return;
                string? selected = null;
                if (!reset)
                {
                    string title = I18nCore.Tr("选择实例图标");
#if NETFRAMEWORK
                    selected = Dlg.PickFile(I18nCore.Tr("PNG 或 JPEG 图片|*.png;*.jpg;*.jpeg"), title);
#else
                    selected = await Dlg.PickFile(title, "*.png", "*.jpg", "*.jpeg");
#endif
                    if (string.IsNullOrEmpty(selected)) return;
                }
                await ChangeAsync(name, path, selected, generation, changed);
            });
            menu.Items.Add(item);
        }
        Add(I18nCore.Tr("更换实例图标…"), false);
        Add(I18nCore.Tr("恢复默认图标"), true);
        menu.Items.Add(new Separator());
    }

    internal static async Task ChangeAsync(string name, string path, string? selected, long generation, Action changed)
    {
        if (!Active || generation != InstanceIcons.Generation) return;
        bool applied;
        try
        {
            applied = await WorkAsync(Edits, () =>
            {
                if (!Active || generation != InstanceIcons.Generation) return false;
                byte[]? pixels = selected == null ? null : InstanceIconImage.Import(selected);
                var store = InstanceIconStore.For(name, path);
                if (!Active || generation != InstanceIcons.Generation) return false;
                if (pixels == null) store.Reset(); else store.Write(pixels);
                return true;
            });
        }
        catch (Exception)
        {
            // Do not send filesystem paths or decoder diagnostics to toast/log handlers.
            throw new IOException(I18nCore.Tr("无法更新实例图标。请检查实例目录和写入权限，选择本地 PNG 或 JPEG（不超过 5 MiB、单边 4096、总像素 4194304）。"));
        }
        if (applied && generation == InstanceIcons.Generation && Active) changed();
    }

    // A new mount, edit, or refresh owns a fresh slot. Detaching cancels queued reads.
    // Only the current slot can touch the row. No shared mutable bitmap cache.
    private sealed class Slot : IDisposable
    {
        private const int Side = InstanceIconStore.Side;
        private readonly Border _target;
        private readonly Child? _fallback;
        private readonly CancellationTokenSource _cancel = new CancellationTokenSource();
#if !NETFRAMEWORK
        private WriteableBitmap? _bitmap;
#endif

        internal Slot(Border target, string name, string path)
        {
            _target = target;
            _fallback = target.Child;
            _ = LoadAsync(name, path, _cancel.Token);
        }

        private async Task LoadAsync(string name, string path, CancellationToken token)
        {
            try
            {
                var pixels = await WorkAsync(Workers, () => InstanceIconStore.For(name, path).Read(), token);
                if (pixels == null || token.IsCancellationRequested || !Active) return;
#if NETFRAMEWORK
                var bitmap = BitmapSource.Create(Side, Side, 96, 96, PixelFormats.Pbgra32, null, pixels, Side * 4);
                bitmap.Freeze();
#else
                var bitmap = _bitmap = new WriteableBitmap(new PixelSize(Side, Side), new Vector(96, 96),
                    PixelFormat.Bgra8888, AlphaFormat.Premul);
                using (var frame = bitmap.Lock())
                    for (int y = 0; y < Side; y++)
                        Marshal.Copy(pixels, y * Side * 4, IntPtr.Add(frame.Address, y * frame.RowBytes), Side * 4);
#endif
                _target.Child = new Rectangle
                {
                    RadiusX = 8, RadiusY = 8, IsHitTestVisible = false,
                    Fill = new ImageBrush(bitmap) { Stretch = Stretch.UniformToFill }
                };
            }
            catch (Exception)
            {
                // A removed instance, missing/corrupt file or detached row keeps its default glyph.
            }
        }

        public void Dispose()
        {
            _cancel.Cancel();
            _cancel.Dispose();
            _target.Child = _fallback;
#if !NETFRAMEWORK
            _bitmap?.Dispose();
#endif
        }
    }
}
