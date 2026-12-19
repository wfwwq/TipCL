#nullable enable
using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using TipCL.Core;
using TipCL.Core.Plugins;
using TipCL.Presentation;

namespace TipCL.ExtensionUi;

/// <summary>Pre-GUI CLI entry point on both desktops. It does not start a Node process,
/// scan third-party directories, initialize an account, launch a game, or fetch news.</summary>
internal static class BundleCommand
{
    internal const string Flag = "--composition";

    internal static int Run(string[] args, TextWriter output, TextWriter errors)
    {
        try
        {
            var host = args.Length == 2 && args[1] == "safe"
                ? new CompositionHost(null, safeMode: true) : CompositionHost.Current;
            using var services = new DefaultServiceBundle(host);
            using var pages = new DesktopPageBundle(host);
            if (host.SafeMode) return Execute(host, args, output, errors);
            var reviewed = new PluginProviderBindings();
            try
            {
#if NETFRAMEWORK
                PluginManager.RestoreCatalogChoices(reviewed, args);
#else
                TipCL.App.Session.CommandLine.RestoreCatalogChoices(reviewed, args);
#endif
                return Execute(host, args, output, errors);
            }
            finally { reviewed.Clear(); }
        }
        catch (Exception)
        {
            errors.WriteLine("Composition change rejected. Check the profile, provider versions, file access and active tasks. Use --composition safe to inspect built-in defaults.");
            return 1;
        }
    }

    // Only inspect an explicit opt-out after a failed default load. Initializing LauncherConfig
    // here would migrate user files. Reuse the bounded, link-rejecting UTF-8 reader instead.
    internal static bool AutomaticUpdatesDisabled(string path)
    {
        try
        {
            var text = CompositionProfile.Read(path);
            if (text == null) return false;
            using var data = JsonDocument.Parse(text);
            return data.RootElement.ValueKind == JsonValueKind.Object &&
                data.RootElement.TryGetProperty("auto_check_update", out var value) && value.ValueKind == JsonValueKind.False;
        }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException or
            JsonException or System.Text.DecoderFallbackException or System.Security.SecurityException)
        {
            return false;
        }
    }

    internal static int Execute(CompositionHost host, string[] args, TextWriter output, TextWriter errors)
    {
        string operation = args.Length > 1 ? args[1] : "";
        bool? migrated = null;
        switch (args.Length)
        {
            case 2 when operation == "list" || operation == "doctor" || operation == "safe":
                break;
            case 2 when operation == "migrate":
                migrated = BundleProfiles.Migrate(host);
                break;
            case 2 when operation == "export":
                output.WriteLine(host.ExportJson());
                return 0;
            case 2 when operation == "inventory":
                foreach (var offer in host.Describe()
                    .OrderBy(entry => entry.Capability, StringComparer.Ordinal)
                    .ThenBy(entry => entry.Provider, StringComparer.Ordinal))
                {
                    output.WriteLine(JsonSerializer.Serialize(new
                    {
                        offer.Capability, offer.Provider, offer.Version,
                        offer.IsDefault, offer.IsAdapter, offer.Selected, offer.Requires
                    }));
                }
                return 0;
            case 3 when operation == "show":
                output.WriteLine(BundleProfiles.Get(args[2]).Json);
                return 0;
            case 3 when operation == "use":
                BundleProfiles.Apply(host, args[2]);
                break;
            case 3 when operation == "import":
                BundleProfiles.Import(host, args[2]);
                break;
            case 4 when operation == "select":
                host.Select(args[2], args[3]);
                break;
            case 3 when operation == "revoke":
                host.Select(args[2], null);
                break;
            default:
                errors.WriteLine("--composition list | doctor | safe | migrate | export | inventory | show ID | use ID | import FILE.json | select CAPABILITY PROVIDER[@VERSION] | revoke CAPABILITY");
                return 2;
        }

        var offers = host.Describe();
        var selected = offers.Where(x => x.Selected)
            .ToDictionary(x => x.Capability, x => x.Provider, StringComparer.Ordinal);
        var account = LaunchAccountPlan.Current(host);
        var java = JavaRuntimePlan.Current(host);
        var diagnosis = CrashPlan.Current(host);
        var format = PlaytimeFormat.Current(host);
        var playtime = PlaytimePlan.Current(host);
        var display = LaunchPresentation.Current(host);
        var workflow = LaunchWorkflow.Current(host);
        var launch = host.Resolve<IPageProvider>("page.launch");
        var cards = (launch as PagePresentation)?.Cards;
        var settings = SettingsSearchPlan.Current(host);
        var management = CatalogManagementPlan.Current(host);
        var globalMods = GlobalModPlan.Current(host);
        var marketBrowse = MarketBrowsePlan.Current(host);
        var favorites = CatalogFavoritesPlan.Current(host);
        var files = CatalogFilesPlan.Current(host);
        var exports = CatalogExportPlan.Current(host);
        var modpack = ModpackExportPolicy.Current(host);
        var assetOrder = AssetOrderPlan.Current(host);
        var loaders = LoaderChoicePlan.Current(host);
        var versionBrowse = VersionBrowsePlan.Current(host);
        var news = host.Resolve<INewsPolicy>("service.news");
        var search = DownloadSearchPolicy.Current(host);
        var transfer = TransferPlan.Current(host);
        var instances = host.ResolveKeepingPending(BusinessServices.Instances, InstanceIndex.Rescue, InstanceIndex.Rescue);
        var saves = host.ResolveKeepingPending(BusinessServices.Saves, SaveIndex.Rescue, SaveIndex.Rescue);
        var saveBackup = BackupPlan.Current(host);
        var saveRestore = RestorePlan.Current(host);
        var instanceCopy = InstanceCopyPlan.Current(host);
        var instanceRepair = InstanceRepairPlan.Current(host);
        var worldImport = WorldImportPlan.Current(host);
        var worldCopy = WorldCopyPlan.Current(host);
        var worldRemoval = WorldRemovalPlan.Current(host);
        var worldExport = WorldExportPlan.Current(host);
        var backupRemoval = BackupRemovalPlan.Current(host);
        var worldDatapack = WorldDatapackPlan.Current(host);
        var firstRun = FirstRunPlan.Current(host);
        var location = GameLocationPlan.Current(host);
        var appearance = AppearancePlan.Current(host);
        var language = LanguagePlan.Current(host);
        var notice = StartupUpdatePlan.Current(host);
        var pending = host.Pending;

        // The built-in Modrinth search preset also relies on the official search file.
        // Reviewed alternatives are independent. A pending choice has its own diagnostic.
        bool Unavailable(string capability) => capability switch
        {
            BusinessServices.News => NewsPolicy.Current(host).Kind == "fallback",
            FirstRunPlan.Capability => !firstRun.Available,
            GameLocationPlan.Capability => !location.Available,
            AppearancePlan.Capability => !appearance.Available,
            LanguagePlan.Capability => !language.Available,
            StartupUpdatePlan.Capability => !host.SafeMode && notice.Kind == "off" &&
                !AutomaticUpdatesDisabled(Path.Combine(new PluginDirs().Home, "config.json")),
            SettingsSearchPlan.Capability => !settings.Available,
            LaunchAccountPlan.Capability => !account.Available,
            JavaRuntimePlan.Capability => !java.Available,
            CrashPlan.Capability => !diagnosis.Available,
            PlaytimeFormat.Capability => format.Kind == "off",
            PlaytimePlan.Capability => !playtime.Available,
            LaunchPresentation.Capability => display.Kind == "off",
            LaunchWorkflow.Capability => !workflow.Available,
            BusinessServices.Transfer => transfer.Kind == "single",
            VersionBrowsePlan.Capability => versionBrowse.Kind != "publisher",
            AssetOrderPlan.Capability => assetOrder.Kind != "publisher",
            LoaderChoicePlan.Capability => loaders.Kind != "publisher",
            DownloadSearchPolicy.Capability => !search.Available,
            CatalogManagementPlan.Capability => !management.Available,
            GlobalModPlan.Capability => !globalMods.Available,
            MarketBrowsePlan.Capability => marketBrowse.Kind == "rescue",
            CatalogFavoritesPlan.Capability => !favorites.Available,
            CatalogFilesPlan.Capability => !files.Available,
            CatalogExportPlan.Capability => !exports.Available,
            ModpackExportPolicy.Capability => modpack.Kind == "off",
            BusinessServices.Instances => instances.Kind == "rescue",
            BusinessServices.Saves => !saves.Available,
            BackupPlan.Capability => saveBackup.Kind == "rescue",
            RestorePlan.Capability => saveRestore.Kind == "rescue",
            InstanceCopyPlan.Capability => instanceCopy.Kind == "rescue",
            InstanceRepairPlan.Capability => instanceRepair.Kind == "rescue",
            WorldImportPlan.Capability => worldImport.Kind == "rescue",
            WorldCopyPlan.Capability => worldCopy.Kind == "rescue",
            WorldRemovalPlan.Capability => worldRemoval.Kind == "rescue",
            WorldExportPlan.Capability => worldExport.Kind == "rescue",
            BackupRemovalPlan.Capability => backupRemoval.Kind == "rescue",
            WorldDatapackPlan.Capability => worldDatapack.Kind == "rescue",
            _ => false
        };
        // A selected alternative can lose its prerequisite default provider; that is
        // an unavailable choice even though the offer itself is an adapter.
        var failed = offers.Where(x => x.Selected && !pending.Contains(x.Capability) &&
            Unavailable(x.Capability)).Select(x => x.Capability);
        var missing = BundleProfiles.Get("default").Choices.Keys.Where(x => !selected.ContainsKey(x))
            .Concat(failed).ToArray();
        bool healthy = string.IsNullOrEmpty(host.LastError) && pending.Count == 0 && missing.Length == 0 &&
            launch != null && news != null && search.Available;
        output.WriteLine(JsonSerializer.Serialize(new
        {
            schema = 1, target = ExtensionPack.Target, platform = ExtensionPack.Platform,
            active = BundleProfiles.Active(host), safeMode = host.SafeMode, hasProfile = host.HasProfile,
            migrated, healthy, missing, pending, generation = host.Generation,
            profiles = BundleProfiles.All.Select(x => new { id = x.Id, sha256 = x.Sha256 }),
            selected,
            runtime = new
            {
                launchAccount = account.Kind,
                javaRuntime = java.Kind,
                crashDiagnosis = diagnosis.Kind,
                playtimeFormat = format.Kind,
                playtimeSummary = playtime.Kind,
                launchDisplay = display.Kind,
                launchWorkflow = workflow.Kind,
                launchRoutes = cards?.Select(x => x.Route).ToArray() ?? Array.Empty<string?>(),
                firstRun = firstRun.Kind,
                gameLocation = location.Kind,
                appearance = appearance.Kind,
                language = language.Kind,
                updateNotice = notice.Kind,
                catalogManagement = management.Kind,
                globalMods = globalMods.Kind,
                marketBrowse = marketBrowse.Kind,
                catalogFavorites = favorites.Kind, catalogFiles = files.Kind, catalogExport = exports.Kind, modpackExport = modpack.Kind,
                loaderChoice = loaders.Kind, versionBrowse = versionBrowse.Kind, assetOrder = assetOrder.Kind,
                probeVersions = versionBrowse.Project(PyDict.Of(
                    "older", PyDict.Of("type", "release", "releaseTime", "2024-01-01"),
                    "variant", PyDict.Of("type", "snapshot", "releaseTime", "2024-03-01"),
                    "newer", PyDict.Of("type", "release", "releaseTime", "2024-02-01"))).Keys.ToArray(),
                settingsSearch = settings.Kind, news = news?.Mode.ToString(), newsPlan = NewsPolicy.Current(host).Kind, search = search.Source.ToString(), searchPlan = search.Kind,
                // Typed probes on synthetic data only; never read actual instances or queue downloads.
                transferPlan = transfer.Kind, probeWorkers = transfer.WorkerCount(4, 8),
                instanceLibrary = instances.Kind, saveCatalog = saves.Available ? saves.Kind : "rescue",
                saveBackup = saveBackup.Kind, saveRestore = saveRestore.Kind,
                instanceCopy = instanceCopy.Kind, instanceRepair = instanceRepair.Kind,
                worldImport = worldImport.Kind,
                worldCopy = worldCopy.Kind,
                worldRemoval = worldRemoval.Kind,
                worldExport = worldExport.Kind,
                backupRemoval = backupRemoval.Kind,
                worldDatapack = worldDatapack.Kind,
                probeOrder = instances.Names("root", new object[] { "zeta", "alpha" }, Array.Empty<string>())
            },
            providers = offers.Select(x => new
            {
                capability = x.Capability, provider = x.Provider, version = x.Version,
                isDefault = x.IsDefault, selected = x.Selected, requires = x.Requires
            })
        }));
        return operation == "doctor" && !healthy ? 1 : 0;
    }
}
