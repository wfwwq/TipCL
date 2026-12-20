// F9：手动「检查更新」必须给可见结果——校验值非法 / 清单拉取失败要按失败报出来，不能静默。
using System.Threading.Tasks;
using TipCL.App.Common;
using TipCL.App.Pages.Settings;
using TipCL.Core;
using TipCL.Core.Launcher;
using Xunit;

namespace TipCL.Tests.App;

[Collection(GlobalStateCollection.Name)]
public class UpdateCheckFeedbackTests
{
    private readonly IApi _api = InProcessApi.Instance;

    [Fact]
    public Task BadShaManifest_IsReportedAsVisibleFailure() => TestApp.RunAsync(async () =>
    {
        var previous = Updater.JsonFetcher;
        try
        {
            Updater.JsonFetcher = _ => PyDict.Of(
                "version", "9.9.9",
                "sha256", "not-a-sha",
                "url", "https://example.invalid/TipCL.zip");

            var info = await _api.CallAsync<PyDict>("check_update");
            Assert.NotNull(info);
            Assert.False(Py.Truthy(info!["has_update"]));
            Assert.False(Py.Truthy(info["ok"]));

            var toast = SettingsPage.UpdateCheckToast(info);
            Assert.NotNull(toast);
            Assert.Equal(I18nCore.Tr("检查更新失败"), toast!.Value.Title);
            Assert.Contains("SHA-256", toast.Value.Body);
        }
        finally { Updater.JsonFetcher = previous; }
    });

    [Fact]
    public Task NoNewerVersion_ShowsTheUpToDateToast() => TestApp.RunAsync(async () =>
    {
        var previous = Updater.JsonFetcher;
        try
        {
            Updater.JsonFetcher = _ => PyDict.Of("version", AppInfo.APP_VERSION, "sha256", new string('a', 64));

            var info = await _api.CallAsync<PyDict>("check_update");
            var toast = SettingsPage.UpdateCheckToast(info!);
            Assert.NotNull(toast);
            Assert.Equal(I18nCore.Tr("已是最新版本"), toast!.Value.Title);
            Assert.Equal(ToastKind.Success, toast.Value.Kind);
        }
        finally { Updater.JsonFetcher = previous; }
    });

    [Fact]
    public Task NewerVersion_DoesNotStealTheDialogWithAToast() => TestApp.RunAsync(async () =>
    {
        var previous = Updater.JsonFetcher;
        try
        {
            Updater.JsonFetcher = _ => PyDict.Of("version", "999.0.0", "sha256", new string('a', 64));

            var info = await _api.CallAsync<PyDict>("check_update");
            Assert.True(Py.Truthy(info!["has_update"]));
            Assert.Null(SettingsPage.UpdateCheckToast(info));
        }
        finally { Updater.JsonFetcher = previous; }
    });
}
