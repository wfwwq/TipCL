// 回归:「导入为文件夹」按钮不再是「建个空实例 + toast 以后再做」,而是真走后台任务调后端
// import_existing_folder,并在任务收尾后刷新左栏实例列表。
// 只有文件选择/命名对话框被绕过(用例直接调按钮背后的 StartFolderImport);
// 源目录、实例目录、版本 JSON 都是真实文件,后端真跑一遍迁移,不 mock 文件系统。
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using TipCL.App.Common;
using TipCL.App.Pages.Library;
using TipCL.Core;
using TipCL.Core.Launcher;
using Xunit;

namespace TipCL.Tests.App;

[Collection(TipCL.Tests.GlobalStateCollection.Name)]
public class LibraryImportWiringTests : IDisposable
{
    private const string Ver = "wiring-1.0";

    private readonly IApi _api = InProcessApi.Instance;
    private readonly string _src;
    private readonly string _inst = "wiring-" + Guid.NewGuid().ToString("N")[..8];
    private readonly string _oldDefault;

    public LibraryImportWiringTests()
    {
        // 造一个最小的「官方文件夹」:versions/<id>/<id>.json 就是后端判定可导入的全部条件
        _src = Path.Combine(Path.GetTempPath(), "tipcl-wiring-" + Guid.NewGuid().ToString("N")[..8]);
        string verDir = Path.Combine(_src, "versions", Ver);
        Directory.CreateDirectory(verDir);
        File.WriteAllText(Path.Combine(verDir, Ver + ".json"),
            $"{{\"id\":\"{Ver}\",\"type\":\"release\",\"mainClass\":\"net.minecraft.client.main.Main\",\"libraries\":[]}}");

        string old = "";
        TestApp.Run(() =>
            old = _api.TryCallAsync("get_setting", "", new { key = "default_instance", dflt = "" }).GetAwaiter().GetResult() ?? "");
        _oldDefault = old;
    }

    public void Dispose()
    {
        TestApp.Run(() =>
        {
            // 导入会把 default_instance 指到新实例:先把原值写回去,再删实例
            try
            {
                _api.CallAsync<object>("save_settings", new { data = new { default_instance = _oldDefault } })
                    .GetAwaiter().GetResult();
            }
            catch (Exception) { }
            try { _api.CallAsync<object>("delete_instance", new { name = _inst }).GetAwaiter().GetResult(); }
            catch (Exception) { }
        });
        try { Directory.Delete(_src, true); } catch (Exception) { }
    }

    [Fact]
    public void ImportFolder_StartsTask_ThenLibraryRefreshes() => TestApp.RunAsync(async () =>
    {
        var page = new LibraryPage();
        page.ShellAttach(null); // 真实生命周期:OnCreate 先拉一次列表

        // 按钮在对话框之后调的就是这一步(AddFolderAsync 最后一行)
        string taskId = page.StartFolderImport(_src, _inst);
        Assert.False(string.IsNullOrEmpty(taskId), "导入没有起后台任务");

        TaskRow? row = null;
        for (int i = 0; i < 200 && (row = TaskStore.Get(taskId)) is not { Finished: true }; i++)
            await Task.Delay(25);
        Assert.NotNull(row);
        Assert.True(row!.Finished, "导入任务没有在 5 秒内收尾");
        Assert.True(row.Success, row.Status);

        // 后端确实搬了版本,而不是只登记了个名字
        Assert.Contains(_inst, Instances.ListInstances());
        Assert.True(File.Exists(Path.Combine(Instances.GetInstancePath(_inst), "versions", Ver, Ver + ".json")),
            "versions/<id>/<id>.json 没有被导入到新实例");

        // WatchTask 收到 finished → LoadAsync 重拉列表:左栏实例行里应出现新实例
        for (int i = 0; i < 100 && !FolderNames(page).Contains(_inst); i++)
            await Task.Delay(25);
        Assert.Contains(_inst, FolderNames(page));
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void CancelFolderImportOnlyBeforePublication(bool late) => TestApp.RunAsync(async () =>
    {
        var page = new LibraryPage();
        var root = Instances.RootDir();
        string id;
        bool accepted = false;
        string target = Path.Combine(root, _inst);
        if (late)
        {
            // The complete child can be published while the real default-instance
            // write is blocked. This is still the running UI task, not a timer race.
            lock (Config.CONFIG._lock)
            {
                id = page.StartFolderImport(_src, _inst);
                Assert.True(SpinWait.SpinUntil(() => Directory.Exists(target), TimeSpan.FromSeconds(10)));
                Assert.False(TaskStore.Get(id)!.Finished);
                accepted = _api.CancelTask(id);
            }
        }
        else
        {
            // BridgeEvent task_added fires synchronously after cancellation is
            // registered and before the detached worker starts.
            void CancelWhenRegistered(ApiEvent ev)
            {
                if (ev.Event == "task_added" && ev.Title.EndsWith(_inst, StringComparison.Ordinal))
                    accepted = _api.CancelTask(ev.TaskId);
            }
            _api.BridgeEvent += CancelWhenRegistered;
            try { id = page.StartFolderImport(_src, _inst); }
            finally { _api.BridgeEvent -= CancelWhenRegistered; }
        }
        Assert.Equal(!late, accepted);
        for (int i = 0; i < 400 && TaskStore.Get(id) is not { Finished: true }; i++) await Task.Delay(25);
        var row = TaskStore.Get(id)!;
        Assert.True(row.Finished);
        Assert.Equal(late, row.Success);
        Assert.Equal(late, Directory.Exists(target));
        Assert.Equal(late ? _inst : _oldDefault, Config.CONFIG.Get("default_instance"));
        if (!late) Assert.Equal(I18nCore.Tr("已取消"), row.Status);
    });

    /// <summary>读页面左栏数据源(私有 List&lt;InstRow&gt;):断言「界面真的刷新了」,不只看后端目录。</summary>
    private static List<string> FolderNames(LibraryPage page)
    {
        FieldInfo field = typeof(LibraryPage).GetField("_instances", BindingFlags.NonPublic | BindingFlags.Instance)!;
        var rows = (IEnumerable)field.GetValue(page)!;
        return rows.Cast<object>()
            .Select(r => (string)r.GetType().GetField("Name")!.GetValue(r)!)
            .ToList();
    }
}
