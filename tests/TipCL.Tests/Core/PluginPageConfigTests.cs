using System.Diagnostics;
using TipCL.Core;
using TipCL.Core.Plugins;
using Xunit;

namespace TipCL.Tests.Core;

[Collection(GlobalStateCollection.Name)]
public sealed class PluginPageConfigTests
{
    [Fact]
    public void SavingFromThePageSdkNotifiesItsRunningExtension()
    {
        var home = Directory.CreateTempSubdirectory("tipcl-page-config-");
        try
        {
            var dirs = new PluginDirs(home.FullName);
            var node = NodeRuntime.Locate(dirs);
            if (node == null) return;
            using var host = new PluginHost(dirs);
            const string id = "page-config";
            string src = Directory.CreateDirectory(Path.Combine(home.FullName, "source")).FullName;
            File.WriteAllText(Path.Combine(src, PluginManifest.FileName), """
                {"id":"page-config","version":"1.0.0","runtime":"node","main":"main.cjs","permissions":["ui"],
                 "config":{"count":{"type":"integer","default":4},"echo":{"type":"integer","default":0}}}
                """);
            File.WriteAllText(Path.Combine(src, "main.cjs"), """
                const fs = require("node:fs"), path = require("node:path");
                module.exports = { apply(ctx) {
                  fs.writeFileSync(path.join(ctx.paths.data, "my-view"), ctx.ui.viewUrl("config"));
                  ctx.config.onChange((key, value) => {
                    fs.appendFileSync(path.join(ctx.paths.data, "changes"), JSON.stringify([key, value, ctx.config.get()[key]]) + "\n");
                    if (key === "count") ctx.config.set("echo", "8").then(() => fs.writeFileSync(path.join(ctx.paths.data, "done"), ""));
                  });
                }};
                """);
            var lifecycle = host.Management();
            using (var plan = lifecycle.PrepareLocal(src)) lifecycle.Execute(plan);
            var started = host.ApproveAndEnable(id, host.Info(id).Manifest.Permissions);
            Assert.True(host.IsRunning(id), PyJson.Dumps(started));

            // Run the actual SDK from this extension's own generated view, with browser-relative fetch.
            // No browser or external connection required. This test observes the backend callback, not SSE.
            string client = Path.Combine(home.FullName, "page.mjs");
            File.WriteAllText(client, """
                import { readFile } from "node:fs/promises";
                const href = new URL(await readFile(process.argv[2], "utf8"));
                const fetchUrl = globalThis.fetch;
                globalThis.fetch = (resource, opts) => fetchUrl(new URL(resource, href), opts);
                const html = await (await fetch(href)).text();
                const cfg = JSON.parse(html.match(/window\.__TIPCL_BOOT__=(.*?);<\/script>/)[1]);
                const js = await (await fetch("/__tipcl/sdk.js")).text();
                const { createTipcl } = await import("data:text/javascript;base64," + Buffer.from(js).toString("base64"));
                globalThis.EventSource = class { addEventListener() {} close() {} };
                const api = createTipcl(cfg);
                await api.config.set("count", "6");
                if ((await api.config.get()).count !== 6) process.exitCode = 1;
                """);
            var start = new ProcessStartInfo(node.Path) { UseShellExecute = false, CreateNoWindow = true };
            start.ArgumentList.Add(client);
            start.ArgumentList.Add(Path.Combine(dirs.DataDir(id), "my-view"));
            using var page = Process.Start(start)!;
            if (!page.WaitForExit(10000)) { page.Kill(entireProcessTree: true); throw new TimeoutException("Page SDK timed out."); }
            Assert.Equal(0, page.ExitCode);
            Assert.Equal(6L, new PluginStateStore(dirs.StateFile).Get(id).Config["count"]);
            string changes = Path.Combine(dirs.DataDir(id), "changes");
            Assert.True(SpinWait.SpinUntil(() => File.Exists(Path.Combine(dirs.DataDir(id), "done")), TimeSpan.FromSeconds(2)),
                "The page committed the value, but the live extension never received it.");
            Assert.Equal(8L, new PluginStateStore(dirs.StateFile).Get(id).Config["echo"]);
            Assert.Equal(new[] { """["count",6,6]""", """["echo",8,8]""" }, File.ReadAllLines(changes));
        }
        finally { home.Delete(true); }
    }
}
