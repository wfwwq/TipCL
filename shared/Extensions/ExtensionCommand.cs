using System;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace TipCL.Core.Plugins;

/// <summary>CLI for inventory, explicit installation and diagnosis. It never executes a supplied entry point.</summary>
public static class ExtensionCommand
{
    public const string Flag = "--extensions";

    public static int Run(string[] args, TextWriter output, TextWriter errors)
    {
        try
        {
            var store = ExtensionPacks.Store;
            switch (args.Length)
            {
                case 2 when args[1] == "list" || args[1] == "doctor":
                    bool healthy = true;
                    foreach (var pack in store.Catalog)
                    {
                        var status = store.Status(pack.Id);
                        if (args[1] == "doctor" && status.Active)
                        {
                            try { ExtensionPacks.Load(pack.Id); }
                            catch (Exception ex) { status.Problem = ex.Message; }
                        }
                        if (status.Problem.Length > 0) healthy = false;
                        output.WriteLine(JsonSerializer.Serialize(new
                        {
                            pack.Id, pack.Version, pack.Name, pack.Capabilities, pack.Engine,
                            pack.Platforms, pack.Compatible, Target = ExtensionPack.Target,
                            pack.FileName, pack.Sha256, status.Installed, status.Enabled, status.Active,
                            status.InstalledVersion, status.UpgradeAvailable, status.RestartRequired, status.HasSavedData, status.Problem
                        }));
                    }
                    return healthy || args[1] == "list" ? 0 : 1;
                case 2 when args[1] == "market":
                    var market = ExtensionPacks.Market;
                    foreach (var pack in market.Listings)
                        output.WriteLine(JsonSerializer.Serialize(new
                        {
                            pack.Id, pack.Name, pack.Version, pack.Engine, pack.HostApi, pack.Platforms,
                            pack.Compatible, Target = ExtensionPack.Target, pack.FileName, pack.Sha256,
                            market.Publisher, market.CatalogFile, market.Available, market.Connected, market.OfflineReady, market.BuildUrl,
                            Download = market.DownloadUri(pack)?.AbsoluteUri
                        }));
                    return 0;
                case 3 when args[1] == "connect":
                    ExtensionPacks.Market.Connect(args[2]);
                    return 0;
                case 2 when args[1] == "disconnect":
                    ExtensionPacks.Market.Disconnect();
                    return 0;
                case 3 when args[1] == "install":
                    var installed = store.Catalog.Any(pack => pack.Id == args[2])
                        ? ExtensionPacks.Market.InstallAsync(args[2]).GetAwaiter().GetResult()
                        : store.Install(args[2]);
                    output.WriteLine(installed.Id);
                    return 0;
                case 3 when args[1] == "enable" || args[1] == "disable":
                    store.SetEnabled(args[2], args[1] == "enable");
                    return 0;
                case 3 when args[1] == "uninstall":
                    store.Uninstall(args[2]);
                    return 0;
                default:
                    errors.WriteLine("--extensions list | doctor | market | connect CATALOG.json | disconnect | install ID | install FILE.tipclx | enable ID | disable ID | uninstall ID");
                    return 2;
            }
        }
        catch (Exception ex)
        {
            errors.WriteLine(ex.Message);
            return 1;
        }
    }
}
