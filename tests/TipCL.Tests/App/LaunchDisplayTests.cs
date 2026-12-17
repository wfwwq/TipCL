using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using TipCL.Core;
using TipCL.Core.Launcher;
using TipCL.Core.Plugins;
using TipCL.Tests.Core;
using Xunit;
#if !WPF_CLIENT_TESTS
using TipCL.App.Common;
using TipCL.App.Session;
#endif

namespace TipCL.Tests.App;

#if !WPF_CLIENT_TESTS
[Collection(GlobalStateCollection.Name)]
#endif
public sealed class LaunchDisplayTests : IDisposable
{
    private const string Id = "compact-fullscreen", Key = "service.launch", Version = "1.20.1";
    private readonly string _previous = Utils.ROOT;
    private readonly string _home = Directory.CreateTempSubdirectory("tipcl-display-").FullName;
    private readonly Func<string, long?> _free = Preflight.FreeBytesHook;
    private readonly Func<string, string> _probe = Java.VersionOutputHook;
#if !WPF_CLIENT_TESTS
    private readonly Action<string, string, string, PyDict> _failure = PluginHooks.OnFailure;
#endif
    private string Profile => Path.Combine(_home, "composition.json");
    private string Result => Path.Combine(_home, "observed.txt");

    public LaunchDisplayTests()
    {
        Utils.SetRoot(_home);
        Config.Reset();
        Preflight.FreeBytesHook = _ => 8L << 30;
        Java.ResetCaches();
        Java.VersionOutputHook = _ => "openjdk version \"17.0.1\"";
    }

    public void Dispose()
    {
        Java.VersionOutputHook = _probe;
        Java.ResetCaches();
        Preflight.FreeBytesHook = _free;
#if !WPF_CLIENT_TESTS
        PluginHooks.OnFailure = _failure;
#endif
        Utils.SetRoot(_previous);
        Config.Reset();
        Directory.Delete(_home, true);
    }

    [Theory]
    [InlineData("[960, 540]", "[0, 540]")]
    [InlineData("[960, 540]", "[960, 1081]")]
    [InlineData("960, 540", "960")]
    [InlineData("960, 540", "960, 540, 1")]
    [InlineData("[960, 540]", "[\"960\", 540]")]
    [InlineData("true", "\"true\"")]
    [InlineData("\"showReady\": true", "\"showReady\": true, \"hideWarnings\": true")]
    [InlineData("\"permissions\": [", "\"permissions\": [\"launcher\", ")]
    [InlineData("\"declarative\"", "\"node\", \"main\": \"index.js\"")]
    public void RejectsMalformedOrPrivilegedDisplayRules(string before, string after)
    {
        var text = File.ReadAllText(ReviewedPlan.Sample(Id));
        Assert.Contains(before, text);
        Assert.Throws<ValueError>(() => PluginManifest.Parse(text.Replace(before, after)));
    }

    private Instance Game()
    {
        string runtime = Path.Combine(Config.CONFIG.java_dir, "fixture");
        string java = Path.Combine(Directory.CreateDirectory(Path.Combine(runtime, "bin")).FullName, "java");
        // Record just the fixture's dimensions, never a command or account data.
        File.WriteAllText(java, "#!/bin/sh\nwhile [ \"$#\" -ge 4 ]; do\n" +
            "if [ \"$1\" = '--width' ] && [ \"$3\" = '--height' ]; then echo \"$2 $4\" >> \"" +
            Result + "\"; exit 0; fi\nshift\ndone\nexit 2\n");
        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(java, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        Utils.WriteJson(Path.Combine(runtime, "runtime.meta.json"), PyDict.Of("major", 17L));
        var game = new Instance(Instances.RootName());
        game.EnsureStandardDirs();
        string version = Path.Combine(game.VersionsDir(), Version);
        Directory.CreateDirectory(Path.Combine(version, "natives"));
        File.WriteAllBytes(Path.Combine(version, Version + ".jar"), [80, 75, 3, 4]);
        File.WriteAllText(Path.Combine(version, Version + ".json"),
            """{"id":"1.20.1","type":"release","javaVersion":{"majorVersion":17},"mainClass":"fixture.Main","libraries":[],"arguments":{"jvm":[],"game":["--width","${resolution_width}","--height","${resolution_height}"]}}""");
        VersionSettings.Save(game, Version, PyDict.Of("java", java, "isolation", "none", "memory_mb", 1024L,
            "window_mode", "fullscreen", "window_width", 800L, "window_height", 450L));
        new AccountManager().AddAccount(PyDict.Of("name", "Fixture", "type", "offline"));
        return game;
    }

    private static async Task AssertPreview(Instance game, string expected)
    {
#if WPF_CLIENT_TESTS
        var api = new BackendApi(new EventBus());
        var args = (List<object>)api.build_launch_command(game.name, Version, "Fixture", "", 1024L, 800L, 450L);
        await Task.CompletedTask;
#else
        var args = (await new InProcessApi().CallAsync<List<object>>("build_launch_command",
            new { instance = game.name, version = Version, account = "Fixture", width = 800, height = 450 }))!;
#endif
        int i = args.IndexOf("--width");
        Assert.InRange(i, 0, args.Count - 4);
        Assert.Equal("--height", args[i + 2]);
        Assert.Equal(expected, args[i + 1] + " " + args[i + 3]);
        Assert.Contains("--fullscreen", args);
    }

    [Fact]
    public async Task ReviewedZipChangesPreviewAndColdProcessWithoutChangingVersionSettings()
    {
        var game = Game();
        var host = new CompositionHost(Profile);
        var zip = ReviewedPlan.Package(_home, Id);
        string file = VersionSettings._file(game, Version);
        var original = File.ReadAllBytes(file);
        string official = ReviewedPlan.Expected("launch-display", "A9BFFA70FC11DFA16B92691830F95EE8BE0100BE358A9A6D1BF6D9B395B2F35C") == "publisher" ? "1280 720" : "800 450";
        await ReviewedPlan.WithManager(host, _home, async manager =>
        {
            await AssertPreview(game, official);
            ReviewedPlan.Install(manager, host, Id, Key, zip);
            await AssertPreview(game, "960 540");
            Assert.Equal(new object[] { 1600L, 900L }, LaunchFlow.ResolveResolution(PyDict.Of("window_mode", "fullscreen"), 1600L, 900L));
            Assert.Equal(new object[] { 800L, 450L }, LaunchFlow.ResolveResolution(PyDict.Of("window_mode", "window"), 800L, 450L));
#if !WPF_CLIENT_TESTS
            var selected = BusinessServices.LaunchView;
            var messages = new[] { "ready", "warn", "error" }.Select(code => PyDict.Of("level", code == "ready" ? "ok" : code,
                "code", code, "title", code, "detail", code)).ToArray();
            Assert.Equal(3, LaunchDisplay.Notices(selected, messages).Count());
#endif
            manager.SetEnabled(Id, false);
            Assert.Contains(Key, host.Pending);
            await AssertPreview(game, "800 450");
#if !WPF_CLIENT_TESTS
            Assert.Throws<LaunchError>(() => selected.CheckActive());
            Assert.Equal(new[] { "[预检:warn] warn: warn", "[预检:error] error: error" }, LaunchDisplay.Notices(BusinessServices.LaunchView, messages));
#endif
            manager.SetEnabled(Id, true);
            await AssertPreview(game, "960 540");
            Assert.False(File.Exists(Result));
        });
#if WPF_CLIENT_TESTS
        var cold = new CompositionHost(Profile);
        await ReviewedPlan.WithManager(cold, _home, async manager =>
        {
            await AssertPreview(game, "800 450");
            typeof(PluginManager).GetMethod("RestoreLaunchWorkflow", BindingFlags.Instance | BindingFlags.NonPublic)!
                .Invoke(manager, Array.Empty<object>());
            await AssertPreview(game, "960 540");
            if (!OperatingSystem.IsWindows())
            {
                var api = new BackendApi(new EventBus());
                var task = api.launch_game(game.name, Version, "Fixture", "", 1024L, 800L, 450L);
                var result = api.wait_task(task, 25L);
                Assert.True(Py.Truthy(result.Get("ok")), Py.S(result.Get("message")));
                Assert.Equal("960 540", Assert.Single(File.ReadAllLines(Result)));
            }
            manager.SetEnabled(Id, false);
            cold.Select(Key, null);
            await AssertPreview(game, official);
        });
#else
        if (!OperatingSystem.IsWindows())
        {
            void Run(bool safe)
            {
                using var scope = CompositionHost.UseForTests(new CompositionHost(Profile, safe));
                using var output = new StringWriter();
                var command = CommandLine.Parse(["-i", game.name, "launch", Version, "--account", "Fixture"]);
                Assert.True(CommandLine.Run(command, new SilentApi(), output) == CliExit.Ok, output.ToString());
            }
            Run(false);
            Run(true);
            var dirs = new PluginDirs(_home);
            File.AppendAllText(Path.Combine(dirs.PluginDir(Id), PluginManifest.FileName), " ");
            Run(false);
            Assert.Equal(new[] { "960 540", official, "800 450" }, File.ReadAllLines(Result));
        }
#endif
        Assert.Equal(original, File.ReadAllBytes(file));
    }
}
