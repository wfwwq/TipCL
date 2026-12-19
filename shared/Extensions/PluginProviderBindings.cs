using System;
using System.Collections.Generic;
using System.Linq;
using TipCL.Core.Launcher;

namespace TipCL.Core.Plugins;

/// <summary>One atomic lease per reviewed extension; only CompositionHost owns the registry.</summary>
internal sealed class PluginProviderBindings
{
    private readonly object _gate = new object();
    private readonly Dictionary<string, IDisposable> _leases = new Dictionary<string, IDisposable>(StringComparer.Ordinal);
    internal CompositionHost Host { get; } = CompositionHost.Current;
    internal bool Bound(string id) { lock (_gate) return _leases.ContainsKey(id); }

    internal bool Busy(string id)
    {
        if (!Bound(id)) return false;
        string owner = ProviderManifest.ProviderId(id);
        return Host.Describe().Any(e => e.IsAdapter && e.Selected && e.Provider == owner && Host.IsBusy(e.Capability));
    }

    // Hosts first verify the installation receipt. All typed objects come from
    // that manifest, never from a runtime registration call or JS return value.
    private static void Configure(CompositionHost.AdapterSet set, PluginManifest m, PluginRecord r)
    {
        if (r == null || r.Id != m.Id || r.Version != m.Version || r.Source == "dev" ||
            !new HashSet<string>(r.GrantedPermissions, StringComparer.Ordinal).SetEquals(m.Permissions))
            throw new ValueError(I18nCore.Tr("扩展或权限已变化，请重新检查安装包。"));
        var grants = r.GrantedPermissions.Where(ProviderManifest.IsCapability).ToArray();
        foreach (var item in ProviderManifest.Read(m.Raw, r.Config))
        {
            void Offer<T>(T value) where T : class =>
                set.Add(item.Capability, value, m.Version, item.Requires, grants);

            switch (item.Value)
            {
                case PagePresentation page: Offer<IPageProvider>(page); break;
                case DownloadSearchPolicy search: Offer<IDownloadSearchPolicy>(search); break;
                case FirstRunPlan firstRun: Offer(firstRun); break;
                case GameLocationPlan gameLocation: Offer(gameLocation); break;
                case AppearancePlan appearance: Offer(appearance); break;
                case LanguagePlan language: Offer(language); break;
                case StartupUpdatePlan notice: Offer(notice); break;
                case LaunchAccountPlan account: Offer(account); break;
                case JavaRuntimePlan java: Offer(java); break;
                case CrashPlan diagnosis: Offer(diagnosis); break;
                case PlaytimeFormat format: Offer(format); break;
                case PlaytimePlan playtime: Offer(playtime); break;
                case LaunchPresentation display: Offer(display); break;
                case LaunchWorkflow workflow: Offer(workflow); break;
                case SettingsSearchPlan settings: Offer(settings); break;
                case CatalogManagementPlan management: Offer(management); break;
                case GlobalModPlan global: Offer(global); break;
                case MarketBrowsePlan market: Offer(market); break;
                case CatalogFavoritesPlan favorites: Offer(favorites); break;
                case CatalogFilesPlan files: Offer(files); break;
                case ModpackExportPolicy modpack: Offer(modpack); break;
                case CatalogExportPlan exports: Offer(exports); break;
                case TransferPlan transfer: Offer(transfer); break;
                case CatalogIndex index: Offer(index); break;
                case VersionBrowsePlan versions: Offer(versions); break;
                case AssetOrderPlan assets: Offer(assets); break;
                case LoaderChoicePlan loaders: Offer(loaders); break;
                case NewsPolicy news: Offer<INewsPolicy>(news); break;
                case InstanceIndex instances: Offer(instances); break;
                case SaveIndex saves:
                    if (saves.HasOwnPresentation && !SavePresentationApproval.Matches(r))
                        throw new ValueError(I18nCore.Tr(SavePresentationApproval.MissingReview));
                    Offer(saves);
                    break;
                case BackupPlan saveBackup: Offer(saveBackup); break;
                case RestorePlan saveRestore: Offer(saveRestore); break;
                case InstanceCopyPlan instanceCopy: Offer(instanceCopy); break;
                case InstanceRepairPlan instanceRepair: Offer(instanceRepair); break;
                case WorldImportPlan worldImport: Offer(worldImport); break;
                case WorldCopyPlan worldCopy: Offer(worldCopy); break;
                case WorldRemovalPlan worldRemoval: Offer(worldRemoval); break;
                case WorldExportPlan worldExport: Offer(worldExport); break;
                case BackupRemovalPlan backupRemoval: Offer(backupRemoval); break;
                case WorldDatapackPlan worldDatapack: Offer(worldDatapack); break;
                default: throw new ValueError("Unsupported adapter.");
            }
        }
    }

    internal void Preflight(PluginManifest m, PluginRecord r)
    {
        if (Host.SafeMode) throw new ValueError(I18nCore.Tr("安全模式下不加载替换功能。"));
        var offered = ProviderManifest.Read(m.Raw);
        foreach (var item in offered)
        {
            foreach (var requirement in item.Requires)
            {
                var parts = requirement.Split('@');
                // A co-declared provider may precede its desktop default at startup.
                // Validate the complete graph below, without selecting it.
                if (offered.All(other => other.Capability != parts[0]) && Host.Version(parts[0]) != parts[1])
                    throw new ValueError(I18nCore.Tr("缺少兼容的功能：") + requirement);
            }
        }
        Host.ValidateAdapters(ProviderManifest.ProviderId(m.Id), set => Configure(set, m, r));
    }

    internal void Bind(PluginManifest m, PluginRecord r, Action? persistView = null)
    {
        lock (_gate)
        {
            if (!r.Enabled) throw new ValueError("The provider is disabled.");
            Preflight(m, r);
            var id = ProviderManifest.ProviderId(m.Id);
            var lease = persistView == null
                ? Host.ReplaceAdapters(id, set => Configure(set, m, r))
                : Host.ReplaceConfiguredView(id, set => Configure(set, m, r), persistView);
            _leases.TryGetValue(m.Id, out var previous);
            _leases[m.Id] = lease;
            previous?.Dispose();
        }
    }

    internal void Revoke(string id)
    {
        lock (_gate)
        {
            if (!_leases.TryGetValue(id, out var lease)) return;
            lease.Dispose();
            _leases.Remove(id);
        }
    }

    internal string[] Clear()
    {
        lock (_gate)
        {
            var ids = _leases.Keys.ToArray();
            foreach (var id in ids) Revoke(id);
            return ids;
        }
    }
}
