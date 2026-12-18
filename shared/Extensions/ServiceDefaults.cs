using System;
using System.Collections.Generic;
using System.Threading;

namespace TipCL.Core.Plugins;

/// <summary>
/// Trusted, offline registration only. Construct once per GUI/CLI lifetime. No
/// constructors touch accounts, worlds, the network, command lines or a game.
/// Only reviewed, data-only policy values may cross the declarative SDK.
/// </summary>
public sealed class DefaultServiceBundle : IDisposable
{
    private List<IDisposable>? _registrations = new();

    public DefaultServiceBundle(CompositionHost host)
    {
        if (host == null) throw new ArgumentNullException(nameof(host));
        void Bind<T>(string id, string provider, T implementation) where T : class =>
            _registrations!.Add(host.RegisterDefault<T>(id, provider, implementation));
        void Offer<T>(string id, string provider, T implementation) where T : class =>
            _registrations!.Add(host.Register<T>(id, provider, implementation));

        try
        {
            Bind<IDownloadSearchPolicy>(BusinessServices.Search, "tipcl.search", DownloadSearchPolicy.Standard);
            Offer<IDownloadSearchPolicy>(BusinessServices.Search, "tipcl.search.modrinth",
                DownloadSearchPolicy.Standard.Available ? new DownloadSearchPolicy(DownloadSourceChoice.Modrinth)
                    : DownloadSearchPolicy.Standard);
            Bind(FirstRunPlan.Capability, "tipcl.first.run", FirstRunPlan.Default);
            Bind(GameLocationPlan.Capability, "tipcl.game.location", GameLocationPlan.Default);
            Bind(AppearancePlan.Capability, "tipcl.appearance", AppearancePlan.Default);
            Bind(LanguagePlan.Capability, "tipcl.language", LanguagePlan.Default);
            Bind(StartupUpdatePlan.Capability, "tipcl.update.notice", StartupUpdatePlan.Default);
            Bind(SettingsSearchPlan.Capability, "tipcl.settings.search", SettingsSearchPlan.Default);
            Bind<INewsPolicy>(BusinessServices.News, "tipcl.news", NewsPolicy.Standard);
            Offer<INewsPolicy>(BusinessServices.News, "tipcl.news.cached", new NewsPolicy(NewsMode.CacheOnly));
            Bind(AssetOrderPlan.Capability, "tipcl.install.assets", AssetOrderPlan.Default);
            Bind(LoaderChoicePlan.Capability, "tipcl.loader.choice", LoaderChoicePlan.Default);
            Bind(BusinessServices.Transfer, "tipcl.download", TransferPlan.Standard);
            Offer(BusinessServices.Transfer, "tipcl.download.serial", TransferPlan.Standard.SerialFiles());
            Bind(VersionBrowsePlan.Capability, "tipcl.download.versions", VersionBrowsePlan.Default);
            Bind(BusinessServices.Catalog, "tipcl.catalog", CatalogIndex.Standard);
            Bind(CatalogManagementPlan.Capability, "tipcl.catalog.manage", CatalogManagementPlan.Default);
            Bind(GlobalModPlan.Capability, "tipcl.mods.global", GlobalModPlan.Default);
            Bind(MarketBrowsePlan.Capability, "tipcl.market.browse", MarketBrowsePlan.Default);
            Bind(CatalogFavoritesPlan.Capability, "tipcl.catalog.favorites", CatalogFavoritesPlan.Default);
            Bind(CatalogFilesPlan.Capability, "tipcl.catalog.files", CatalogFilesPlan.Default);
            Bind(ModpackExportPolicy.Capability, "tipcl.modpack.export", ModpackExportPolicy.Default);
            Bind(CatalogExportPlan.Capability, "tipcl.catalog.export", CatalogExportPlan.Default);
            Bind(BusinessServices.Auth, "tipcl.auth", AccountStatus.Standard);
            Bind(BusinessServices.Instances, "tipcl.instances", InstanceIndex.Standard);
            Offer(BusinessServices.Instances, "tipcl.instances.sorted", InstanceIndex.Sorted);
            Bind(BusinessServices.Saves, "tipcl.saves", SaveIndex.Standard);
            Offer(BusinessServices.Saves, "tipcl.saves.latest", SaveIndex.Latest);
            Bind(BackupPlan.Capability, "tipcl.saves.backup", BackupPlan.Default);
            Bind(RestorePlan.Capability, "tipcl.saves.restore", RestorePlan.Default);
            Bind(InstanceCopyPlan.Capability, "tipcl.instances.copy", InstanceCopyPlan.Default);
            Bind(InstanceRepairPlan.Capability, "tipcl.instances.repair", InstanceRepairPlan.Default);
            Bind(WorldImportPlan.Capability, "tipcl.saves.import", WorldImportPlan.Default);
            Bind(LaunchAccountPlan.Capability, "tipcl.launch.account", LaunchAccountPlan.Default);
            Bind(JavaRuntimePlan.Capability, "tipcl.java.runtime", JavaRuntimePlan.Default);
            Bind(CrashPlan.Capability, "tipcl.crash.diagnosis", CrashPlan.Default);
            Bind(PlaytimePlan.Capability, "tipcl.playtime.summary", PlaytimePlan.Default);
            Bind(WorldCopyPlan.Capability, "tipcl.saves.copy", WorldCopyPlan.Default);
            Bind(WorldRemovalPlan.Capability, "tipcl.saves.remove", WorldRemovalPlan.Default);
            Bind(WorldExportPlan.Capability, "tipcl.saves.export", WorldExportPlan.Default);
            Bind(BackupRemovalPlan.Capability, "tipcl.saves.backup.remove", BackupRemovalPlan.Default);
            Bind(WorldDatapackPlan.Capability, "tipcl.saves.datapack", WorldDatapackPlan.Default);
            Bind(PlaytimeFormat.Capability, "tipcl.playtime", PlaytimeFormat.Standard);
            Offer(BusinessServices.Playtime, "tipcl.playtime.clock", PlaytimeFormat.Clock);
            Bind(LaunchPresentation.Capability, "tipcl.launch", LaunchPresentation.Standard);
            Bind(LaunchWorkflow.Capability, "tipcl.launch.workflow", LaunchWorkflow.Default);
            Bind(BusinessServices.Ai, "tipcl.ai", AiPresentation.Standard);
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    public void Dispose()
    {
        var registrations = Interlocked.Exchange(ref _registrations, null);
        if (registrations == null) return;
        for (int i = registrations.Count - 1; i >= 0; --i) registrations[i].Dispose();
    }
}

/// <summary>
/// Lookup at the point of use, never in a page constructor. Older callers,
/// safe mode and unregistered/removed providers keep the original default.
/// Long operations acquire a host lease before lookup and keep their snapshot.
/// </summary>
internal static class BusinessServices
{
    internal const string Search = DownloadSearchPolicy.Capability;
    internal const string Transfer = "service.download.transfer";
    internal const string Catalog = "service.catalog";
    internal const string News = "service.news";
    internal const string Auth = "service.auth.status";
    internal const string Instances = "service.instances";
    internal const string Saves = "service.saves";
    internal const string Playtime = PlaytimeFormat.Capability;
    internal const string Launch = LaunchPresentation.Capability;
    internal const string Ai = "service.ai";

    private static CompositionHost Host => CompositionHost.Current;

    internal static IDisposable Hold(string id) => Host.Acquire(id);

    internal static T Get<T>(string id, T fallback) where T : class =>
        Host.Resolve<T>(id) ?? fallback;

    internal static TransferPlan TransferPlanner => TransferPlan.Current(Host);
    internal static CatalogIndex Metadata => Get(Catalog, CatalogIndex.Standard);
    internal static bool AllowsNearestRelease =>
        Host.ResolveKeepingPending(Catalog, CatalogIndex.Standard, CatalogIndex.ExactBase) != CatalogIndex.ExactBase;
    internal static AccountStatus Identity => Get(Auth, AccountStatus.Standard);
    internal static InstanceIndex Discovery => Host.ResolveKeepingPending(Instances, InstanceIndex.Standard, InstanceIndex.Rescue);
    internal static SaveIndex SaveCatalog => Host.ResolveKeepingPending(Saves, SaveIndex.Standard, SaveIndex.Rescue);
    internal static PlaytimeFormat Duration => PlaytimeFormat.Current(Host);
    internal static LaunchPresentation LaunchView => LaunchPresentation.Current(Host);
    internal static AiPresentation Models => Get(Ai, AiPresentation.Standard);

    // Reject foreign CLR implementations without ever evaluating their getters.
    internal static DownloadSearchPolicy SearchSource => DownloadSearchPolicy.Require();
    internal static NewsPolicy NewsSource =>
        NewsPolicy.Current(Host);
}
