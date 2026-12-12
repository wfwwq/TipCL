using System;
using System.IO;
using System.Text.Json;

namespace TipCL.Core.Plugins;

/// <summary>Offline CLI for inventory, deployment and diagnosis. It never executes a supplied entry point.</summary>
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
                            status.RestartRequired, status.HasSavedData, status.Problem
                        }));
                    }
                    return healthy || args[1] == "list" ? 0 : 1;
                case 3 when args[1] == "install":
                    output.WriteLine(store.Install(args[2]).Id);
                    return 0;
                case 3 when args[1] == "enable" || args[1] == "disable":
                    store.SetEnabled(args[2], args[1] == "enable");
                    return 0;
                case 3 when args[1] == "uninstall":
                    store.Uninstall(args[2]);
                    return 0;
                default:
                    errors.WriteLine("--extensions list | doctor | install FILE.tipclx | enable ID | disable ID | uninstall ID");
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
