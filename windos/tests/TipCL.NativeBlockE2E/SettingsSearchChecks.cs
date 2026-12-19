using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;
using TipCL.Core;
using TipCL.Core.Launcher;
using TipCL.Core.Plugins;
using TipCL.Pages;
using static TipCL.NativeBlockE2E.DesktopCompositionChecks;

namespace TipCL.NativeBlockE2E;

// Run on a Windows interactive desktop, within a fresh TIPCL_HOME. Only the
// settings control is shown; no main shell, background startup or network bridge.
internal static class SettingsSearchChecks
{
    private const string Id = "rule-settings-search", Cap = SettingsSearchPlan.Capability;
    private const string Other = "service.instances", OtherProvider = "tipcl.instances.sorted";

    internal static void Run(string zip, string mode)
    {
        var host = CompositionHost.Current;
        using var defaults = new DefaultServiceBundle(host);
        host.Select(Other, OtherProvider);
        bool stock = mode == "publisher";
        Require(stock || mode == "missing" || mode == "corrupt", "unknown sidecar mode");
        Require(File.Exists(Path.Combine(AppContext.BaseDirectory, "official-runtime", "settings-search.json")) ==
            (mode != "missing") && SettingsSearchPlan.Default.Available == stock, "unexpected physical sidecar or loader state");
        var manager = new PluginManager(null, null);
        var window = new Window { Width = 980, Height = 600, ShowInTaskbar = false };
        try
        {
            var page = new SettingsPage();
            var search = Field<TextBox>(page, "_settingsSearch");
            var recover = Field<Button>(page, "_restoreSearch");
            var hits = Field<List<Button>>(page, "_resultButtons");
            var memory = Field<Slider>(page, "_mem");
            var draft = Field<TextBox>(page, "_cfKey");
            var nav = Field<ToggleButton[]>(page, "_nav");
            void Pump() => window.Dispatcher.Invoke(DispatcherPriority.ContextIdle, new Action(() => { }));
            void Click(ButtonBase button) => button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            int Tab() => Field<int>(page, "_current");
            void Query(string q) { search.Focus(); search.Text = q; Pump(); }
            window.Content = page;
            window.Show();
            Require(window.IsActive || window.Activate(), "a foreground interactive desktop is required");
            Pump();
            Require(page.IsLoaded && search.IsVisible == stock && !recover.IsVisible, "initial WPF search visibility");
            string? Snapshot() => File.Exists(Config.CONFIG_FILE) ? File.ReadAllText(Config.CONFIG_FILE) : null;
            var before = Snapshot();
            double initialMemory = memory.Value;
            draft.Text = "unsaved example";

            Install(manager, zip);
            if (stock)
            {
                Query("xmx");
                Click(hits.Single());  // queues default editor focus at Loaded priority
            }
            host.Select(Cap, "community." + Id);
            Pump();
            Require(search.IsVisible && !recover.IsVisible && !memory.IsKeyboardFocusWithin, "stale default focus after replacement");
            Query("xmx");
            Require(hits.Count == 0, "default alias leaked into community search");
            Click(nav[3]);
            Query("hydrate");
            Click(hits.Single());
            Pump();
            Require(Tab() == 0 && search.IsKeyboardFocusWithin && !memory.IsKeyboardFocusWithin, "community section focus");
            Click(nav[3]);
            Query("hydrate");
            var old = hits.Single();
            manager.SetEnabled(Id, false);
            string unresolved = host.ExportJson();
            var permissions = manager.Granted(Id).ToArray();
            Click(old); // before the queued render/refresh, exercise the stale WPF control
            Pump();
            Require(Tab() == 3 && search.Text == "hydrate" && !search.IsVisible && hits.Count == 0,
                "stale result navigated or unresolved selection stayed visible");
            Require(recover.IsVisible == stock && host.Pending.Contains(Cap) && host.ExportJson() == unresolved,
                "unresolved WPF selection changed before elected recovery");
            if (stock) Click(recover);
            Pump();
            Require(search.IsVisible == stock && !recover.IsVisible && hits.Count == 0,
                "elected recovery did not restore the available WPF default");
            Require(host.Pending.Contains(Cap) != stock && host.Provider(Other) == OtherProvider
                && permissions.SequenceEqual(manager.Granted(Id)) && !manager.State.Get(Id).Enabled && !manager.HostRunning,
                "WPF recovery changed an unrelated selection or plugin state");
            if (stock)
            {
                Query("xmx");
                Click(hits.Single());
                Pump();
                Require(Tab() == 0 && memory.IsKeyboardFocusWithin, "default WPF editor focus not restored");
            }
            Require(memory.Value == initialMemory && draft.Text == "unsaved example" && before == Snapshot(),
                "navigation changed memory, draft or saved settings");
            Console.WriteLine("[PASS] WPF settings-search " + mode);
        }
        finally { window.Close(); manager.Shutdown(TimeSpan.FromSeconds(1)); }
    }

    private static void Install(PluginManager manager, string zip)
    {
        using var events = manager.Bus.Subscribe();
        try
        {
            manager.Market.InstallPackage(null, zip, new PluginMarket.InstallOptions { Source = "local", Verified = false, SkipConfirm = true });
            Require(!manager.State.Get(Id).Enabled && manager.Granted(Id).Count == 0, "install granted permission");
            Require(Py.Truthy(manager.SetEnabled(Id, true).Get("pending")), "missing consent prompt");
            PyDict? consent = null;
            Require(SpinWait.SpinUntil(() =>
            {
                while (events.TryTake(out var ev))
                    if (ev.Get("event") is "plugins.confirm") { consent = (PyDict)ev["data"]; return true; }
                return false;
            }, TimeSpan.FromSeconds(5)), "no consent event");
            Require(Equals(consent!.Get("plugin"), Id) && consent.Get("runtime") is "declarative" &&
                !Py.Truthy(consent.Get("system")) && Py.ListOr(consent.Get("newPermissions")).Select(Py.S).SequenceEqual(new[] { Cap }),
                "permission scope");
            Require(manager.Reply(Py.S(consent["request_id"]), true) &&
                SpinWait.SpinUntil(() => manager.Get(Id).State == "running", TimeSpan.FromSeconds(5)) &&
                manager.Granted(Id).SequenceEqual(new[] { Cap }) && !manager.HostRunning, "approved data-only installation");
        }
        finally { manager.Bus.Unsubscribe(events); }
    }
}
