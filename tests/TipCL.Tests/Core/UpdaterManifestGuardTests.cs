// 仓库中的两个更新源只能一起切换。未发布的构建不能把假摘要暴露给已安装的客户端。
// 1.4.0 发布准备阶段仅接受 1.3.0 已发布清单的固定指纹；拿到正式资产后一起回填。
// R22: 64 个 0 能通过运行时格式校验，所以仓库守卫必须额外拒绝它和其他占位值。
using System;
using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using TipCL.Core;
using TipCL.Core.Launcher;
using Xunit;

namespace TipCL.Tests.Core;

[Collection(TipCL.Tests.GlobalStateCollection.Name)]
public class UpdaterManifestGuardTests
{
    /// <summary>R22 那个洞的形状:64 个 0。格式合法 ⇒ 会被 `ValidSha256` 放行 ⇒ 兜底失效。</summary>
    private const string AllZeroSha = "0000000000000000000000000000000000000000000000000000000000000000";

    /// <summary>合成的**格式非法**占位值(R22 修法里给仓库清单用的就是它这个形状)。第三个用例拿它当输入,与仓库清单当前状态解耦。</summary>
    private const string PlaceholderSha = "REPLACE-WITH-THE-REAL-SHA256";

    /// <summary>仓库根那份清单:从测试输出目录往上找(仓库布局:`update-linux.json` 在仓库根)。</summary>
    private static string ManifestPath()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        for (int i = 0; i < 10 && dir != null; i++, dir = dir.Parent)
        {
            string candidate = Path.Combine(dir.FullName, "update-linux.json");
            if (File.Exists(candidate)) return candidate;
        }
        throw new InvalidOperationException(
            "从 " + AppContext.BaseDirectory + " 往上找不到 update-linux.json —— 这个守卫用例必须能读到仓库里那份清单");
    }

    private static (string Version, string Sha256, string Url, string Notes) ReadManifest()
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(ManifestPath()));
        JsonElement root = doc.RootElement;
        static string Str(JsonElement e, string key) => e.TryGetProperty(key, out JsonElement v) ? v.GetString() ?? "" : "";
        return (Str(root, "version"), Str(root, "sha256"), Str(root, "url"), Str(root, "notes"));
    }

    [Fact]
    public void CommittedManifests_AreACompleteReleaseOrThePinnedPreviousPair()
    {
        string root = Path.GetDirectoryName(ManifestPath())!;
        Assert.True(Updater.ValidSha256(AllZeroSha)); // 运行时仅检查格式，不能将其等同于有效发布。
        Assert.True(ReleaseManifestPair.Read(root).Matches(AppInfo.APP_VERSION),
            "两个清单必须同时匹配当前版本，或精确匹配 1.4.0 构建期间允许的整对 1.3.0 已发布清单");
        Assert.True(Updater.ValidSha256(ReadManifest().Sha256));
    }

    // 固定的历史样本：发布后工作树会换成新清单，测试仍须覆盖过渡期和 Windows CRLF 检出。
    private const string Notes130 = "布局 v3:编辑条上移、区块改虚线框+悬停标签、新增「添加」抽屉、只留列表/网格;设置→布局分成外观/导航/页面/方案/高级五组,JSON 改在独立窗口,旧布局照读。Linux 补齐账号/存档/整合包/模组开发等 AI 工具与 MCP Server;微软账号重启后不用重登(优先密钥环,否则 600 权限文件);MCP 只收 JSON、拒绝异常 Origin/Host,Windows 外部写操作也弹确认;Linux 包附 .sha256。 2026-12-01 重新打包：含插件运行时（启动自动加载、启用前权限确认、宿主 AI/工具/钩子 API）与 macOS 预览版（arm64/x64，未签名）。";

    private static string Manifest(string version, string name, string digest, string notes) =>
        $$"""
        {
          "version": "{{version}}",
          "notes": "{{notes}}",
          "url": "https://github.com/wfwwq/TipCL/releases/download/v{{version}}/{{name}}",
          "sha256": "{{digest}}"
        }
        """.Replace("\r\n", "\n") + "\n";

    private static ReleaseManifestPair Previous => new(
        Manifest("1.3.0", "TipCL.exe", ReleaseManifestPair.WindowsAsset130, Notes130),
        Manifest("1.3.0", "TipCL-linux-x64.AppImage", ReleaseManifestPair.LinuxAsset130, Notes130));

    private static string FixtureHash(string platform) =>
        Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(platform))).ToLowerInvariant();

    private static ReleaseManifestPair Published => new(
        Manifest("1.4.0", "TipCL.exe", FixtureHash("windows"), "Windows release"),
        Manifest("1.4.0", "TipCL-linux-x64.AppImage", FixtureHash("linux"), "Linux release"));

    [Fact]
    public void StagingIsPinnedToOneRuntimeAndTwoExactFiles()
    {
        var previous = Previous;
        Assert.True(previous.Matches("1.3.0"));
        Assert.True(previous.Matches("1.4.0"));
        Assert.True(new ReleaseManifestPair(previous.Windows.Replace("\n", "\r\n"),
            previous.Linux.Replace("\n", "\r\n")).Matches("1.4.0"));
        Assert.False(previous.Matches("1.4.1"));
        Assert.False((previous with { Windows = previous.Windows + " " }).Matches("1.4.0"));
        Assert.False((previous with { Linux = previous.Linux.Replace(Notes130, "edited") }).Matches("1.4.0"));
        Assert.False((previous with { Windows = previous.Windows.Replace(ReleaseManifestPair.WindowsAsset130,
            FixtureHash("unpublished")) }).Matches("1.4.0"));
    }

    [Fact]
    public void BackfillRequiresBothAssetsAndTheirMatchingReleaseUrls()
    {
        var published = Published;
        Assert.True(published.Matches("1.4.0"));
        Assert.False(published.Matches("1.3.0"));
        Assert.False((published with { Windows = Previous.Windows }).Matches("1.4.0"));
        Assert.False((published with { Linux = Previous.Linux }).Matches("1.4.0"));
        foreach (var invalid in new[]
        {
            published.Windows.Replace("v1.4.0/", "v1.3.0/"),
            published.Windows.Replace("github.com", "example.com"),
            published.Windows.Replace("TipCL.exe", "TipCL-linux-x64.AppImage"),
            published.Windows.Replace("Windows release", " "),
            published.Windows.Replace(FixtureHash("windows"), ReleaseManifestPair.WindowsAsset130),
            published.Windows.Replace(FixtureHash("windows"), FixtureHash("linux")),
            published.Windows.Replace(FixtureHash("windows"), AllZeroSha),
            published.Windows.Replace(FixtureHash("windows"), PlaceholderSha),
            published.Windows.Replace(FixtureHash("windows"), new string('a', 64)),
        })
            Assert.False((published with { Windows = invalid }).Matches("1.4.0"));
        Assert.False((published with { Linux = published.Linux.Replace(FixtureHash("linux"),
            ReleaseManifestPair.LinuxAsset130) }).Matches("1.4.0"));
    }

    // 版本相同或正在准备下一版本时，已发布清单均不得被误报为可升级版本。
    [Fact]
    public void CommittedManifest_AsIs_NeverClaimsAnUpdateIsAvailable()
    {
        (string version, string sha, string url, string notes) = ReadManifest();
        Assert.False(string.IsNullOrEmpty(version));

        Updater.JsonFetcher = _ => PyDict.Of("version", version, "notes", notes, "url", url, "sha256", sha);
        try
        {
            PyDict res = Updater.Check();

            Assert.False(Py.Truthy(res["has_update"]));
            Assert.Equal(AppInfo.APP_VERSION, Py.S(res["current"]));
        }
        finally
        {
            Updater.JsonFetcher = null;
        }
    }

    /// <summary>
    /// R22 那条安全网的回归:拿**合成的格式非法占位值**(`REPLACE-WITH-THE-REAL-SHA256`)**配上一个更高的 version**
    /// (模拟"有人抬了版本号、却忘了换掉占位 sha"—— 这正是当年踩进去的路径),客户端必须**当场拒绝**并说明原因,
    /// 而不是「发现新版本」→ 下载 → 失败。真机证据:T2(截图 `scratch/update-e2e2/t2-10-toast-02.png`)。
    ///
    /// R31-B2 修订:本用例**不再拿仓库清单里的 sha256 当输入**(那样一旦发版日把仓库清单回填成真 sha,
    /// 本用例的模拟前提就崩了 —— 它会变成"用一个真 sha 去测占位拒绝",测的东西根本不是 R22 那条),
    /// 改用合成的占位常量 ⇒ 无论仓库那份清单是**占位**还是**已回填**,这条防御都被守住。
    /// </summary>
    [Fact]
    public void SyntheticPlaceholderSha_WithABumpedVersion_IsRefusedByCheck()
    {
        (string Version, string Sha256, string Url, string Notes) manifest = ReadManifest();

        // 前提断言(按新语义 = 只针对**合成输入**本身,不再依赖仓库清单的当前状态):
        // 这个合成占位值必须**格式非法**,否则本用例退化成"格式合法的 sha 被拒",测不到 R22 那条。
        Assert.False(
            Updater.ValidSha256(PlaceholderSha),
            $"合成占位值 `{PlaceholderSha}` 必须是格式非法的 —— 它是本用例的前提,前提变了就得重写这条用例");

        Updater.JsonFetcher = _ => PyDict.Of(
            "version", "99.9.9", "notes", manifest.Notes, "url", manifest.Url, "sha256", PlaceholderSha);
        try
        {
            PyDict res = Updater.Check();

            Assert.False(Py.Truthy(res["has_update"]), "占位 sha 竟然被当成了可用更新");
            Assert.False(Py.Truthy(res["ok"]), "占位 sha 没有被判成'拒绝'");
            Assert.Contains("SHA-256", Py.S(res["message"]));
        }
        finally
        {
            Updater.JsonFetcher = null;
        }
    }
}
