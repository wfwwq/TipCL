// AI-workshop：ToolRunner 的分部 —— 模组工坊 5 个工具的分发。 // i18n:ignore-file(工具结果给模型看)
//
// 共享的 ToolRunner.cs 只加一组 case；其余全在这里，和 ModDevMcp 分部同一个风格。
using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using TipCL.Core;

namespace TipCL.Core.Launcher.Ai;

public sealed partial class ToolRunner
{
    private async Task<object?> ExecuteWorkshopAsync(ToolCall call, PyDict args, CancellationToken ct)
    {
        switch (call.name)
        {
            case "mod_workshop_info":
                return await Task.Run(WorkshopService.Info, ct).ConfigureAwait(false);

            case "mod_workshop_create":
                return await Task.Run(() => WorkshopService.Create(args), ct).ConfigureAwait(false);

            case "mod_workshop_build":
                return await WorkshopBuildAsync(args, ct).ConfigureAwait(false);

            case "mod_workshop_install":
                return await Task.Run(() => WorkshopService.Install(args), ct).ConfigureAwait(false);

            case "mod_workshop_clean":
                return await Task.Run(() => WorkshopService.Clean(Py.S(args.Get("what"))), ct).ConfigureAwait(false);

            default:
                return ToolErr(call.name, "unknown_tool", "没有这个工具: " + call.name, "");
        }
    }

    private async Task<object?> WorkshopBuildAsync(PyDict args, CancellationToken ct)
    {
        string project = Py.S(args.Get("project")).Trim().ToLowerInvariant();
        bool wait = Py.Truthy(args.Get("wait"));
        // 先把参数校验完（工程不存在 / 名字不合法都在这抛），再起后台任务，避免白占一个任务位
        string dir = WorkshopService.ProjectDir(project);
        if (!Directory.Exists(dir))
        {
            throw new FileNotFoundException("工坊里没有 " + project + " 这个工程（先用 mod_workshop_create 建）");
        }
        PyDict meta = WorkshopProject.ReadMeta(dir);
        string combo = Py.S(meta.Get("loader")) + "-" + Py.S(meta.Get("mc_version"));

        if (ModDevTasks.RunningOf("mod_workshop_build") is { } busy)
        {
            return PyDict.Of("ok", false, "error", "busy", "task_id", busy.Id,
                "message", "已经有一个构建在跑（" + busy.Title + "），等它结束再来；可用 get_task_status 查它");
        }

        ModDevTask task = ModDevTasks.Start("mod_workshop_build", "编译 " + project + " / " + combo,
            (t, tok) => WorkshopService.BuildAsync(project, t.Log, tok));
        if (!wait)
        {
            return PyDict.Of("ok", true, "task_id", task.Id, "project", project, "combo", combo,
                "message", "构建已开始（首次要下载 JDK 与 Gradle，可能几分钟）。用 get_task_status(task_id=" + task.Id +
                           ", wait_seconds=60) 轮询；结束后 result 里有 ok / jar / log_tail");
        }
        try
        {
            await ModDevTasks.WaitAsync(task, TimeSpan.FromSeconds(60), ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            ModDevTasks.Cancel(task.Id);
            throw;
        }
        if (task.Result is { } result)
        {
            return new PyDict(result) { ["task_id"] = task.Id, ["state"] = task.State };
        }
        return task.ToDict(200);
    }
}
