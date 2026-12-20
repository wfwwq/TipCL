using System;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Controls;
using TipCL.App.Common;
using TipCL.App.Pages.Layout;
using TipCL.App.Ui;
using TipCL.Core;
using TipCL.Core.Launcher;
using TipCL.Core.Plugins;
using PluginRuntime = TipCL.App.Common.Plugins.PluginRuntime;
using U = TipCL.App.Ui.Ui;

namespace TipCL.App.Pages.Plugins;

public sealed partial class PluginsPage
{
    // StartTaskAsync returns the queued row, not completion. Do not release a staged
    // plan while its worker still owns it, even when cancellation was requested.
    internal static async Task<T> RunPluginJobAsync<T>(string title, PluginLifecycle manager,
        Func<T> work, IApi? queue = null)
    {
        var api = queue ?? InProcessApi.Instance;
        var result = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        var row = await api.StartTaskAsync(title, async (progress, token) =>
        {
            try
            {
                token.ThrowIfCancellationRequested();
                manager.Cancellation = token;
                manager.Log = text => { progress.Log(text); progress.Report(text); };
                result.TrySetResult(await Task.Run(work, token).ConfigureAwait(false));
            }
            catch (OperationCanceledException)
            {
                result.TrySetCanceled();
                throw;
            }
            catch (Exception ex)
            {
                if (token.IsCancellationRequested) result.TrySetCanceled();
                else result.TrySetException(ex);
                throw;
            }
        });

        // A queue can reject or cancel a job before entering its callback. Cover
        // both the finished event and a row that already finished on return.
        void Finished(ApiEvent e)
        {
            if (e.Event == "finished" && e.TaskId == row.Id) CompleteSkipped(e.Message);
        }
        void CompleteSkipped(string message)
        {
            if (result.Task.IsCompleted) return;
            if (row.CancelRequested || message == I18nCore.Tr("已取消")) result.TrySetCanceled();
            else result.TrySetException(new InvalidOperationException(
                string.IsNullOrWhiteSpace(message) ? I18nCore.Tr("扩展任务未执行") : message));
        }
        api.BridgeEvent += Finished;
        try
        {
            if (row.Finished) CompleteSkipped(row.Status);
            return await result.Task;
        }
        finally { api.BridgeEvent -= Finished; }
    }

    // All local paths, including drag-and-drop and developer links, share this
    // second confirmation. A file picker or a generic trust notice is not consent.
    internal static Task<bool> ReviewLocalInstallAsync(string path, bool dev)
    {
        var manager = PluginRuntime.Host.Management();
        return ReviewInstallAsync(manager, I18nCore.Tr("解析本地扩展依赖"),
            () => manager.PrepareLocal(path, dev));
    }

    internal static async Task<bool> ReviewInstallAsync(PluginLifecycle manager, string title,
        Func<PluginLifecycle.Plan> prepare, Window? owner = null)
    {
        using var plan = await RunPluginJobAsync(title, manager, prepare);
        if (!await ConfirmInstallAsync(plan.Describe(), owner)) return false;
        await RunPluginJobAsync(I18nCore.Tr("安装扩展及依赖"), manager,
            () => { manager.Execute(plan); return true; });
        return true;
    }

    internal static Task<bool> ConfirmInstallAsync(string description, Window? owner = null)
    {
        var body = U.V(12,
            U.Txt(I18nCore.Tr("请核对以下清单。安装或更新的扩展及依赖将保持禁用，须逐个确认权限后才能启用。")).Wrap(),
            new ScrollViewer { Content = U.Txt(description).Wrap(), MaxHeight = 310 },
            U.Muted(I18nCore.Tr("Node 扩展启用后可以读写文件、联网和运行程序。请只安装你信任的扩展。")).Wrap());
        return Dlg.Ask(I18nCore.Tr("安装扩展及依赖"), body, I18nCore.Tr("安装"), danger: true, width: 580, owner: owner);
    }

    private async Task ManagePluginAsync(PluginInfo p)
    {
        try
        {
            var host = PluginRuntime.Host;
            var manager = host.Management();
            var body = U.V(12);
            Window? Owner() => TopLevel.GetTopLevel(body) as Window;

            async Task Act(Func<Task> action)
            {
                if (!body.IsEnabled) return;
                body.IsEnabled = false;
                try { await action(); }
                catch (OperationCanceledException) { ToastHost.Show(I18nCore.Tr("已取消"), p.DisplayName); }
                catch (Exception ex) { ToastHost.Show(I18nCore.Tr("管理失败"), ex.Message, ToastKind.Error); }
                finally { body.IsEnabled = true; }
            }

            async Task RefreshAsync()
            {
                PluginUiRefresh();
                if (_marketLoaded) await LoadMarketAsync(refresh: false);
                await LoadInstalledAsync();
            }

            string dependents = string.Join(", ", manager.Dependents(p.Id, false));
            if (dependents.Length > 0)
            {
                body.Children.Add(U.Muted(I18nCore.Tr("依赖此扩展：") + dependents).Wrap());
                body.Children.Add(U.Btn(I18nCore.Tr("停用依赖此扩展的扩展"), BtnKind.Soft, async delegate
                {
                    await Act(async () =>
                    {
                        var ids = manager.Dependents(p.Id);
                        if (ids.Count == 0 || !await Dlg.Confirm(I18nCore.Tr("停用以下扩展？"), string.Join(", ", ids), owner: Owner())) return;
                        await Task.Run(() => manager.DisableDependents(p.Id, ids));
                        await RefreshAsync();
                    });
                }));
            }

            bool IsPinned() => !string.IsNullOrEmpty(host.StateStore.Get(p.Id)?.PinnedVersion);
            var pin = new CheckBox { Content = I18nCore.Tr("固定当前版本"), IsChecked = IsPinned() };
            pin.Click += async delegate
            {
                await Act(async () =>
                {
                    try { manager.SetPinned(p.Id, pin.IsChecked == true); }
                    finally { pin.IsChecked = IsPinned(); }
                    await RefreshAsync();
                });
            };
            body.Children.Add(pin);

            if (p.Runtime == "node")
            {
                bool Isolated() => host.StateStore.Get(p.Id)?.HostMode == "isolated";
                var isolated = new CheckBox { Content = I18nCore.Tr("使用独立 Node 进程（重新启用后生效）"), IsChecked = Isolated() };
                isolated.Click += delegate
                {
                    try { manager.SetHostMode(p.Id, isolated.IsChecked == true ? "isolated" : "shared"); }
                    catch (Exception ex) { ToastHost.Show(I18nCore.Tr("管理失败"), ex.Message, ToastKind.Error); }
                    finally { isolated.IsChecked = Isolated(); }
                };
                body.Children.Add(isolated);
                body.Children.Add(U.Muted(I18nCore.Tr("独立进程只能隔离故障，不是权限沙箱。跨扩展共享对象需要使用共享进程。")).Wrap());
                body.Children.Add(U.Btn(I18nCore.Tr("安装兼容的 Node"), BtnKind.Soft, async delegate
                {
                    await Act(async () =>
                    {
                        if (!await ConfirmNodeAsync(p, Owner())) return;
                        await RunPluginJobAsync(I18nCore.Tr("安装兼容的 Node"), manager,
                            () => { manager.ProvisionNode(p.Id); return true; });
                        ToastHost.Show(I18nCore.Tr("Node 已就绪"), p.DisplayName, ToastKind.Success);
                    });
                }));
            }

            var history = manager.History(p.Id).Where(row => Py.S(row.Get("version")).Length > 0).ToList();
            if (history.Count > 0)
            {
                var data = new CheckBox
                {
                    Content = I18nCore.Tr("回退时恢复当时的数据与配置（当前状态会先备份）"),
                    IsChecked = false,
                };
                body.Children.Add(data);
                foreach (var row in history)
                {
                    string key = Py.S(row.Get("key"));
                    string label = Py.S(row.Get("version")) + " · " + Py.S(row.Get("time"));
                    body.Children.Add(U.Btn(string.Format(I18nCore.Tr("回退到 {0}"), label), BtnKind.Soft, async delegate
                    {
                        await Act(async () =>
                        {
                            bool restore = data.IsChecked == true;
                            string details = restore
                                ? I18nCore.Tr("将恢复此版本及其数据与配置，当前状态会先备份。")
                                : I18nCore.Tr("将恢复此版本，保留当前数据与配置。");
                            if (!await Dlg.Confirm(I18nCore.Tr("回退扩展"),
                                p.Id + " · " + label + "\n" + details + "\n" + I18nCore.Tr("回退后扩展将保持禁用，须重新确认权限。"),
                                I18nCore.Tr("回退"), danger: true, owner: Owner())) return;
                            await RunPluginJobAsync(I18nCore.Tr("回退扩展") + " " + p.DisplayName, manager,
                                () => { manager.Rollback(p.Id, key, restore); return true; });
                            ToastHost.Show(I18nCore.Tr("回退完成"), p.DisplayName, ToastKind.Success);
                            Owner()?.Close(); // History and version pins are stale after replacing the package.
                            await RefreshAsync();
                        });
                    }));
                }
            }

            await Dlg.Panel(I18nCore.Tr("版本与运行管理") + " · " + p.DisplayName,
                new ScrollViewer { Content = body, MaxHeight = 460 }, 590);
        }
        catch (Exception ex) { ToastHost.Show(I18nCore.Tr("管理失败"), ex.Message, ToastKind.Error); }
    }

    internal static Task<bool> ConfirmNodeAsync(PluginInfo p, Window? owner)
        => Dlg.Confirm(I18nCore.Tr("安装兼容的 Node"), p.Id + "\n" +
            I18nCore.Tr("将从 nodejs.org 下载适用于当前系统的兼容 Node.js 并校验 SHA-256。此操作不会启用扩展。"),
            I18nCore.Tr("下载并安装"), owner: owner);
}
