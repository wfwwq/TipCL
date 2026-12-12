using System;
using System.Linq;
using System.Collections.Generic;
using TipCL.Core.Launcher;

namespace TipCL.Core.Plugins;

public sealed partial class PluginHost
{
    public PyDict ApproveAndEnable(string id, IList<string> grantedPermissions)
    {
        lock (PluginLifecycle.Gate)
        {
            _store.Load();
            var m = Info(id)?.Manifest ?? throw new ValueError(I18nCore.Tr("扩展不存在：") + id);
            var approved = _store.Get(id);
            if (approved?.Source == "dev") AdvancedExtensions.RequireDevTools();
            if ((approved?.Managed == true && (approved.Version != m.Version
                    || approved.ManifestHash != PluginLifecycle.ManifestHash(m)))
                || grantedPermissions == null || !new HashSet<string>(m.Permissions).SetEquals(grantedPermissions))
                throw new ValueError(I18nCore.Tr("扩展或权限已变化，请重新检查安装包。"));
            if (approved?.ContentHash.Length > 0 && approved.ContentHash != PluginLifecycle.ContentHash(_dirs.PluginDir(id)))
                throw new ValueError(I18nCore.Tr("扩展或权限已变化，请重新检查安装包。"));
            foreach (var dependency in m.Dependencies)
                if (_store.Get(dependency.Key)?.Enabled != true || !IsRunning(dependency.Key)
                    || !SemVer.Satisfies(_store.Get(dependency.Key).Version, dependency.Value))
                    throw new ValueError(I18nCore.Tr("请先启用依赖：") + dependency.Key);
            _store.Update(id, r =>
            {
                r.Managed = true;
                r.Version = m.Version;
                r.ManifestHash = PluginLifecycle.ManifestHash(m);
                r.GrantedPermissions = m.Permissions.Distinct().ToList();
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
