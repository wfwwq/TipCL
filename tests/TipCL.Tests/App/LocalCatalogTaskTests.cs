using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using TipCL.App.Common;
using TipCL.Core;
using TipCL.Core.Launcher;
using Xunit;

namespace TipCL.Tests.App;

[Collection(GlobalStateCollection.Name)]
public sealed class LocalCatalogTaskTests
{
    private sealed class NoTransport(Action observe) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            observe();
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("[]") });
        }
    }

    [Theory]
    [InlineData("mod", "mods", ".jar")]
    [InlineData("resourcepack", "resourcepacks", ".zip")]
    [InlineData("shader", "shaderpacks", ".zip")]
    [InlineData("datapack", "datapacks", ".zip")]
    public Task SelectedLocalFileNeverBecomesAnOnlineProject(string kind, string subdir, string extension) =>
        TestApp.RunAsync(async () =>
        {
            string root = Utils.ROOT;
            var previousConfig = Config.CONFIG.data.Copy();
            var previousHandler = HttpHandlerHook.Wrap;
            var home = Directory.CreateTempSubdirectory("tipcl-local-catalog-");
            var tasks = new List<string>();
            int attempts = 0;
            try
            {
                // Both ordinary catalog HTTP channels get a terminal in-memory handler.
                HttpHandlerHook.Wrap = (transport, _) =>
                {
                    transport.Dispose();
                    return new NoTransport(() => Interlocked.Increment(ref attempts));
                };
                Net.ResetClients();
                Utils.SetRoot(home.FullName);
                Config.Reset();
                Config.CONFIG.Set("instances_dir", Path.Combine(home.FullName, "game"));
                const string instance = "Local-Catalog-Fixture";
                var inst = new Instance(instance);
                inst.Create();
                var api = InProcessApi.Instance;
                string method = "install_" + kind;
                string present = Path.Combine(home.FullName, "present" + extension);
                string missing = Path.Combine(home.FullName, "missing" + extension);
                byte[] bytes = [1, 20, 23, 81];
                File.WriteAllBytes(present, bytes);
                File.WriteAllBytes(missing, bytes);
                File.Delete(missing); // A selected local fixture disappeared before its task ran.

                Task<TaskRow> Local(string path) => Run(new
                {
                    name = Path.GetFileName(path),
                    instance,
                    extra = new { instance, path, source = "本地" },
                });

                var copied = await Local(present);
                Assert.True(copied.Success, copied.Status);
                Assert.Equal(bytes, File.ReadAllBytes(Path.Combine(inst.path, subdir, Path.GetFileName(present))));
                Assert.Equal(0, Volatile.Read(ref attempts));

                var vanished = await Local(missing);
                Assert.False(vanished.Success);
                Assert.False(File.Exists(Path.Combine(inst.path, subdir, Path.GetFileName(missing))));
                Assert.Equal(0, Volatile.Read(ref attempts));
                Assert.Equal(I18nCore.Tr("文件不存在：") + Path.GetFileName(missing), vanished.Status);

                // An explicitly online project remains a separate route. An empty fake response
                // is sufficient to show the normal lookup is used without any network transport.
                foreach (string? path in new[] { null, "" })
                {
                    int before = Volatile.Read(ref attempts);
                    var online = await Run(new
                    {
                        name = "fixture-project", instance,
                        extra = new Dictionary<string, object?>
                        {
                            ["instance"] = instance, ["source"] = "Modrinth", ["slug"] = "fixture-project",
                            ["version_id"] = "fixture-release", ["path"] = path,
                        },
                    });
                    Assert.False(online.Success);
                    Assert.True(Volatile.Read(ref attempts) > before, "an empty or null path must not block an explicit online request");
                }

                async Task<TaskRow> Run(object request)
                {
                    string id = Assert.IsType<string>(await api.CallAsync<string>(method, request));
                    tasks.Add(id);
                    var waiter = Assert.IsType<PyDict>(await api.CallAsync<PyDict>("wait_task", new { task_id = id, timeout = 10L }));
                    Assert.True(Py.Truthy(waiter.Get("finished")), "catalog task did not finish");
                    return Assert.IsType<TaskRow>(TaskStore.Get(id));
                }
            }
            finally
            {
                foreach (var id in tasks) TaskStore.Remove(id);
                HttpHandlerHook.Wrap = previousHandler;
                Net.ResetClients();
                Utils.SetRoot(root);
                Config.Reset();
                Config.CONFIG.data = previousConfig;
                home.Delete(true);
            }
        });
}
