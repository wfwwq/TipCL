using System;
using System.Linq;
using System.Collections.Generic;
using TipCL.Core.Launcher;

namespace TipCL.Core.Plugins;

public sealed partial class PluginHost
{
    public PyDict ApproveAndEnable(string id, IList<string> grantedPermissions) =>
        ApproveAndEnable(id, grantedPermissions, null);

    // The same id, version and grant list can describe a *different* package
    // by the time a user responds to the prompt. Bind it to the displayed receipt.
    internal PyDict ApproveAndEnable(string id, IList<string> grantedPermissions, string expectedContentHash,
        ProviderReviewPurpose purpose = ProviderReviewPurpose.None)
    {
        lock (PluginLifecycle.Gate)
        {
            _store.Load();
            var m = Info(id)?.Manifest ?? throw new ValueError(I18nCore.Tr("扩展不存在：") + id);
            var approved = _store.Get(id);
            PluginLifecycle.RejectForeign(approved);
            if (expectedContentHash != null && expectedContentHash != (approved?.ContentHash ?? ""))
                throw new ValueError(I18nCore.Tr("扩展或权限已变化，请重新检查安装包。"));
            if (m.IsDeclarative) ProviderManifest.CheckPackage(_dirs.PluginDir(id));
            if (m.HasProviders && (approved?.Managed != true || approved.Source == "dev" || approved.ContentHash.Length != 64))
                throw new ValueError(I18nCore.Tr("扩展或权限已变化，请重新检查安装包。"));
            if (approved?.Source == "dev") AdvancedExtensions.RequireDevTools();
            if ((approved?.Managed == true && (approved.Version != m.Version
                    || approved.ManifestHash != PluginLifecycle.ManifestHash(m)))
                || grantedPermissions == null || !new HashSet<string>(m.Permissions).SetEquals(grantedPermissions))
                throw new ValueError(I18nCore.Tr("扩展或权限已变化，请重新检查安装包。"));
            if (approved?.ContentHash.Length > 0 && approved.ContentHash != PluginLifecycle.ContentHash(_dirs.PluginDir(id)))
                throw new ValueError(I18nCore.Tr("扩展或权限已变化，请重新检查安装包。"));
            bool reviewPresentation = SavePresentationApproval.Required(m);
            string presentationReceipt = reviewPresentation ? SavePresentationApproval.Receipt(approved) : "";
            if (reviewPresentation && (purpose != ProviderReviewPurpose.SavePresentationV2 ||
                string.IsNullOrEmpty(expectedContentHash) || presentationReceipt.Length == 0))
                throw new ValueError(I18nCore.Tr(SavePresentationApproval.MissingReview));
            if (!reviewPresentation && purpose != ProviderReviewPurpose.None)
                throw new ValueError(I18nCore.Tr("扩展或权限已变化，请重新检查安装包。"));
            foreach (var dependency in m.Dependencies)
                if (_store.Get(dependency.Key)?.Enabled != true || !IsRunning(dependency.Key)
                    || !SemVer.Satisfies(_store.Get(dependency.Key).Version, dependency.Value))
                    throw new ValueError(I18nCore.Tr("请先启用依赖：") + dependency.Key);
            PluginRecord preview = null;
            if (m.HasProviders)
            {
                preview = PluginRecord.FromDict(id, approved.ToDict());
                preview.GrantedPermissions = grantedPermissions.ToList();
                if (reviewPresentation)
                {
                    preview.RequiresConsent = false;
                    preview.SavePresentationReceipt = presentationReceipt;
                }
                Runtime.Providers.Preflight(m, preview);
            }
            if (reviewPresentation)
                _store.CommitSavePresentationApproval(preview);
            else
                _store.Update(id, r =>
                {
                    r.Managed = true;
                    r.Version = m.Version;
                    r.ManifestHash = PluginLifecycle.ManifestHash(m);
                    r.GrantedPermissions = m.Permissions.Distinct().ToList();
                    r.SavePresentationReceipt = "";
                    r.RequiresConsent = false;
                });
            return SetEnabled(id, true, grantedPermissions);
        }
    }

    public PluginLifecycle Management(Action<string> log = null)
    {
        var market = new PluginMarket();
        PluginLifecycle management = null;
        management = new PluginLifecycle(_dirs, _store)
        {
            Entries = () => market.Entries(false),
            Log = log ?? (_ => { }),
            Stop = id => Runtime.Stop(id),
            Install = i =>
            {
                if (i.Source == "dev")
                {
                    Installer.LinkDev(i.Package);
                }
                else Installer.InstallPackage(i.Package, i.Source, i.Market, i.Manifest.Id, i.Manifest.Version,
                    log: management.Log, cancellation: management.Cancellation, prepareDependencies: true);
                _store.Load();
                Changed?.Invoke(i.Manifest.Id);
                Changed?.Invoke("");
            }
        };
        return management;
    }
}
