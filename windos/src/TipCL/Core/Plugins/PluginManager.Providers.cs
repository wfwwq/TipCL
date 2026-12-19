using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using TipCL.Core.Launcher;

namespace TipCL.Core.Plugins;

public sealed partial class PluginManager
{
    internal readonly PluginProviderBindings Providers = new PluginProviderBindings();
    private readonly Dictionary<string, object> _pendingViewReviews = new Dictionary<string, object>();

    // Legacy Node/.NET registrations do not have review receipts. This code path
    // accepts only the single, data-only manifest written by the WPF installer.
    internal static string ViewDigest(byte[] payload)
    {
        using var sha = SHA256.Create();
        return Convert.ToBase64String(sha.ComputeHash(payload));
    }

    private PluginManifest ReviewedView(PluginInstance p, PluginRecord record)
    {
        if (p.Dir != Dirs.PluginDir(p.Id) || p.Manifest?.IsDeclarative != true)
            throw new ValueError(I18nCore.Tr("扩展或权限已变化，请重新检查安装包。"));
        var reviewed = ReadReviewedView(Dirs, record, p.Id, TipclVersion);
        if (PyJson.Dumps(reviewed.Raw) != PyJson.Dumps(p.Manifest.Raw))
            throw new ValueError(I18nCore.Tr("扩展或权限已变化，请重新检查安装包。"));
        return reviewed;
    }

    private static PluginManifest ReadReviewedView(PluginDirs dirs, PluginRecord record, string id, string tipclVersion)
    {
        if (record?.Source != "wpf-view" || record.ManagedElsewhere || record.Id != id)
            throw new ValueError(I18nCore.Tr("扩展或权限已变化，请重新检查安装包。"));
        string folder = dirs.PluginDir(id);
        ProviderManifest.CheckPackage(folder);
        byte[] payload = File.ReadAllBytes(Path.Combine(folder, PluginManifest.FileName));
        if (ViewDigest(payload) != record.ViewReceipt)
            throw new ValueError(I18nCore.Tr("扩展或权限已变化，请重新检查安装包。"));
        var reviewed = PluginManifest.Parse(new UTF8Encoding(false, true).GetString(payload));
        if (!reviewed.IsDeclarative || reviewed.Id != id || reviewed.Version != record.Version || !reviewed.EngineOk(tipclVersion, out _))
            throw new ValueError(I18nCore.Tr("扩展或权限已变化，请重新检查安装包。"));
        return reviewed;
    }

    // The composition command has no PluginManager instance: do not discover folders,
    // touch secrets, rescue state files, or start runtime adapters here.
    internal static void RestoreCatalogChoices(PluginProviderBindings providers, string[] args)
    {
        if (args.Length < 2) return;
        string command = args[1];
        bool select = args.Length == 4 && command == "select";
        if (!select && !(args.Length == 2 && command is "list" or "doctor" or "inventory") &&
            !(args.Length == 3 && command == "revoke")) return;
        var dirs = new PluginDirs();
        foreach (string capability in new[] { BusinessServices.Catalog, VersionBrowsePlan.Capability, LoaderChoicePlan.Capability })
        {
            string? id = providers.Host.PendingPackage(capability);
            if (select && args[2] == capability)
            {
                string owner = CompositionProfile.Reference(args[3], out _);
                const string prefix = "community.";
                if (owner.StartsWith(prefix, StringComparison.Ordinal)) id = owner.Substring(prefix.Length);
            }
            if (id == null || !PluginManifest.IsValidId(id)) continue;
            try
            {
                var record = PluginStateStore.Inspect(dirs.StateFile, id);
                if (record?.Enabled != true || record.GrantedPermissions.Count != 1 ||
                    !record.GrantedPermissions.Contains(capability)) continue;
                var manifest = ReadReviewedView(dirs, record, id, AppInfo.APP_VERSION);
                if (manifest.Permissions.Contains(capability)) providers.Bind(manifest, record);
            }
            catch (Exception ex) when (ex is PyException or IOException or UnauthorizedAccessException or InvalidOperationException or DecoderFallbackException)
            {
                // An unreadable, stale or foreign receipt leaves this choice pending.
            }
        }
    }

    // A desktop shortcut can launch before the asynchronous discovery pass starts.
    // Restore only the selected, consented data package, never the legacy Node/CLR host.
    internal void RestoreLaunchWorkflow()
    {
        lock (_loadLock)
        {
            RestoreSelected(LaunchPresentation.Capability);
            RestoreSelected(LaunchWorkflow.Capability);
            RestoreSelected(PlaytimeFormat.Capability);
            RestoreSelected(PlaytimePlan.Capability);
            RestoreSelected(CrashPlan.Capability);
            RestoreSelected(JavaRuntimePlan.Capability);
            RestoreSelected(LaunchAccountPlan.Capability);
        }
    }

    private void RestoreSelected(string capability)
    {
        string? id = Providers.Host.PendingPackage(capability);
        if (id == null || !PluginManifest.IsValidId(id)) return;
        var record = State.Get(id);
        if (record?.Enabled != true || record.Source != "wpf-view" || record.ManagedElsewhere ||
            !record.GrantedPermissions.Contains(capability)) return;
        try
        {
            ProviderManifest.CheckPackage(Dirs.PluginDir(id));
            var view = DiscoverOne(record);
            if (view.Manifest?.IsDeclarative == true && view.Manifest.Permissions.Contains(capability)) MountView(view);
        }
        catch (Exception ex) when (ex is PyException or IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            Providers.Revoke(id);
        }
    }

    private void MountView(PluginInstance p, bool rebind = false)
    {
        var record = State.Get(p.Id);
        var reviewed = ReviewedView(p, record);
        if (_shuttingDown || Providers.Host.SafeMode || !record.Enabled)
            throw new ValueError("View disabled.");
        if (rebind || !Providers.Bound(p.Id)) Providers.Bind(reviewed, record);
        else Providers.Preflight(reviewed, record);
        SetState(p, "running", "");
    }

    private PyDict EnableView(PluginInstance p, PluginRecord record)
    {
        var m = ReviewedView(p, record);
        var preview = PluginRecord.FromDict(p.Id, record.ToDict());
        var receipt = record.ViewReceipt;
        preview.GrantedPermissions = m.Permissions.ToList();
        bool presentation = SavePresentationApproval.Required(m);
        bool prompt = !new HashSet<string>(m.Permissions).SetEquals(record.GrantedPermissions)
            || (presentation && !SavePresentationApproval.Matches(record));
        if (presentation && prompt)
            preview.SavePresentationReceipt = SavePresentationApproval.Receipt(preview);
        Providers.Preflight(m, preview);
        var ticket = new object();
        bool IsCurrent() => _pendingViewReviews.TryGetValue(p.Id, out var current) && current == ticket;
        void Apply()
        {
            lock (_loadLock)
            {
                if (prompt && !IsCurrent()) return;
                var current = State.Get(p.Id);
                if (_shuttingDown || Get(p.Id) != p || current?.ViewReceipt != receipt) return;
                var reviewed = ReviewedView(p, current);
                if (presentation && !prompt && !SavePresentationApproval.Matches(current)) return;
                Providers.Preflight(reviewed, preview);
                void Enable(PluginRecord r)
                {
                    if (r.ViewReceipt != receipt || r.Source != "wpf-view") throw new ValueError("Review expired.");
                    r.Enabled = true;
                    r.GrantedPermissions = reviewed.Permissions.ToList();
                    if (presentation && prompt)
                        r.SavePresentationReceipt = SavePresentationApproval.Receipt(r);
                }
                if (presentation && prompt) State.UpdateSavePresentationReview(p.Id, Enable);
                else State.Update(p.Id, Enable);
                MountView(p);
                EmitChanged();
            }
        }
        if (!prompt)
        {
            Apply();
            return PyDict.Of("ok", true, "state", p.State);
        }
        if (_pendingViewReviews.ContainsKey(p.Id))
            return PyDict.Of("ok", true, "pending", true, "state", p.State);
        _pendingViewReviews[p.Id] = ticket;
        ThreadPool.QueueUserWorkItem(async _ =>
        {
            try
            {
                // Only the host's actual WPF permission modal can acknowledge this
                // additional purpose. The generic plugins_confirm waiter is V1 only.
                bool approved = presentation
                    ? await TipCL.Pages.Plugins.PluginConfirm.ShowSavePresentationAsync(m, () =>
                    {
                        lock (_loadLock)
                            return !_shuttingDown && IsCurrent() && Get(p.Id) == p
                                && State.Get(p.Id)?.ViewReceipt == receipt;
                    }).ConfigureAwait(false)
                    : ConfirmPermissions(p.Id, m.Permissions, m.Permissions, false, "enable",
                        PyDict.Of("runtime", "declarative", "name", m.Name, "version", m.Version));
                if (approved) Apply();
            }
            catch (Exception ex)
            {
                lock (_loadLock)
                    if (IsCurrent() && Get(p.Id) == p && State.Get(p.Id)?.ViewReceipt == receipt)
                        SetState(p, "error", ex.Message);
            }
            finally
            {
                lock (_loadLock) if (IsCurrent()) _pendingViewReviews.Remove(p.Id);
                EmitChanged();
            }
        });
        return PyDict.Of("ok", true, "pending", true, "state", p.State);
    }

    // Separate from the public legacy reload RPC; never a code reload.
    internal void ReloadView(string id)
    {
        lock (_loadLock)
        {
            var p = Require(id);
            if (p.State != "running" || !Providers.Bound(id)) throw new ValueError("View not active.");
            MountView(p, rebind: true);
        }
    }
}
