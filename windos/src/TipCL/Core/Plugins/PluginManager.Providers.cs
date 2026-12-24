using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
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
        if (record?.Source != "wpf-view" || record.ManagedElsewhere || record.Id != p.Id ||
            p.Dir != Dirs.PluginDir(p.Id) || p.Manifest?.IsDeclarative != true)
            throw new ValueError(I18nCore.Tr("扩展或权限已变化，请重新检查安装包。"));
        ProviderManifest.CheckPackage(p.Dir);
        byte[] payload = File.ReadAllBytes(Path.Combine(p.Dir, PluginManifest.FileName));
        if (ViewDigest(payload) != record.ViewReceipt)
            throw new ValueError(I18nCore.Tr("扩展或权限已变化，请重新检查安装包。"));
        var reviewed = PluginManifest.Parse(new UTF8Encoding(false, true).GetString(payload));
        if (!reviewed.IsDeclarative || reviewed.Id != record.Id || reviewed.Version != record.Version ||
            PyJson.Dumps(reviewed.Raw) != PyJson.Dumps(p.Manifest.Raw) || !reviewed.EngineOk(TipclVersion, out _))
            throw new ValueError(I18nCore.Tr("扩展或权限已变化，请重新检查安装包。"));
        return reviewed;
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
        Providers.Preflight(m, preview);
        bool prompt = !new HashSet<string>(m.Permissions).SetEquals(record.GrantedPermissions);
        var ticket = new object();
        bool IsCurrent() => _pendingViewReviews.TryGetValue(p.Id, out var current) && current == ticket;
        void Apply()
        {
            lock (_loadLock)
            {
                if (prompt && !IsCurrent()) return;
                if (_shuttingDown || Get(p.Id) != p || State.Get(p.Id)?.ViewReceipt != receipt) return;
                ReviewedView(p, State.Get(p.Id));
                Providers.Preflight(m, preview);
                State.Update(p.Id, r =>
                {
                    if (r.ViewReceipt != receipt || r.Source != "wpf-view") throw new ValueError("Review expired.");
                    r.Enabled = true;
                    r.GrantedPermissions = m.Permissions.ToList();
                });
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
        _ = FinishReviewAsync();
        return PyDict.Of("ok", true, "pending", true, "state", p.State);

        async Task FinishReviewAsync()
        {
            try
            {
                if (await ConfirmPermissionsAsync(p.Id, m.Permissions, m.Permissions, false, "enable",
                    PyDict.Of("runtime", "declarative", "name", m.Name, "version", m.Version)).ConfigureAwait(false)) Apply();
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
        }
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
