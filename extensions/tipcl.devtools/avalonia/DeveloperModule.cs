#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using TipCL.App.Common;

namespace TipCL.Core.Launcher.Ai;

internal sealed class DeveloperModule : IDeveloperTools
{
    public DeveloperModule() => ModDevHost.HostTaskProbe ??= TaskProbe;

    public IEnumerable<object> Schemas() => ModDevSchemas.Schemas().Concat(WorkshopSchemas.Schemas()).Concat(ContentTools.Schemas());
    public string? Label(string name, PyDict? args) => ContentPreview.Label(name, args) ?? ModDevText.Label(name, args);
    public PyDict? ChangePreview(string name, PyDict? args, string instance) =>
        ContentPreview.ChangePreview(name, args, instance) ?? ModDevText.ChangePreview(name, args, instance);
    public List<string>? AffectedPaths(string name, PyDict? args, string instance) =>
        ContentTools.Handles(name) ? ContentTools.AffectedPaths(name, args, instance) :
        ModDevSchemas.Handles(name) ? ModDevOps.AffectedPathsFor(name, args, instance) : null;
    public void SnapshotNewDirs(string chat, string turn, string name, PyDict? args, string instance) =>
        ContentTools.SnapshotNewDirs(chat, turn, name, args, instance);
    public bool ForceAsk(ToolCall call, string instance) => DeveloperRunner.ForceAsk(call, instance);
    public string NonDevReason => ModDevText.NonDevReason();
    public Task<object?> RunAsync(ToolRunner runner, ToolCall call, PyDict args, CancellationToken ct)
    {
        if (ContentTools.Handles(call.name))
            return Task.FromResult<object?>(ContentTools.Run(call.name, args, runner.InstName(args)));
        var local = new DeveloperRunner(runner);
        return WorkshopSchemas.Handles(call.name)
            ? local.ExecuteWorkshopAsync(call, args, ct)
            : local.ExecuteModDevAsync(call, args, ct);
    }
    public Task SelfCheckAsync(Action<string, bool> check)
    {
        ContentTools.SelfCheck(check);
        return AiSelfTestModDev.VerifyAsync(check);
    }

    /// <summary>按 task_id 读 TaskStore 的一行(给 Core 的 ModDevHost.HostTaskProbe);没有就 null。</summary>
    internal static PyDict? TaskProbe(string id)
    {
        TaskRow? row = TaskStore.Get(id ?? "");
        if (row == null)
        {
            return null;
        }
        return PyDict.Of(
            "title", row.Title,
            "status", row.Status,
            "finished", row.Finished,
            "success", row.Success,
            "progress", row.Indeterminate && !row.Finished ? -1L : (long)Math.Round(row.Progress),
            "log", row.LogText);
    }

    public string Prompt =>
        // AI2-content:数据包 / 资源包 / KubeJS 脚本的使用指引(Windows 版没有对应段落)
        "\n\n# 数据包 / 资源包 / KubeJS 脚本\n" + // i18n:ignore(AI2-content:给模型看的提示词)
        "- 改配方、战利品、进度、函数:优先 create_datapack 写数据包(写在某个存档的 datapacks 下);只有实例装了 KubeJS、又需要动态逻辑(按条件改配方、监听事件)时才用 write_kubejs_script。\n" + // i18n:ignore(AI2-content:给模型看的提示词)
        "- 改物品名 / 翻译、方块模型、换贴图:create_resourcepack;贴图只能用用户附带的 png(消息末尾给出的本地路径),不要自己生成图片。\n" + // i18n:ignore(AI2-content:给模型看的提示词)
        "- 工具说 MC 版本推断不出或不在对照表里时,问用户确认版本,不要自己编格式号;已有同名包要改时传 update=true。校验报错就按报错改内容再试。\n" + // i18n:ignore(AI2-content:给模型看的提示词)
        "- 写完提醒用户:数据包在游戏里 /reload,资源包按 F3+T,服务端脚本 /reload、启动脚本要重启游戏;用户说没生效时用 validate_content 查加载报错。\n" + // i18n:ignore(AI2-content:给模型看的提示词)
        "- 不要用 fs_write 写脚本或数据包。" + // i18n:ignore(AI2-content:给模型看的提示词)
        // AI-workshop:内置 AI 自己写 / 编译模组的流程(Linux 侧新增;Windows 版没有这个能力)
        "\n\n# 模组工坊(自己写模组)\n" + // i18n:ignore(AI-workshop:给模型看的提示词)
        "- 用户说「写个模组 / 做个模组」:先 mod_workshop_info 看支持哪些加载器与 MC 版本,组合不支持就用 ask_user 问清;然后 mod_workshop_create(loader / mc_version / mod_id)。\n" + // i18n:ignore(AI-workshop:给模型看的提示词)
        "- 源码在工程 src/main/java/com/example/<mod_id>/,用 fs_write 改;资源在 src/main/resources(fabric.mod.json / mods.toml 已生成,改 id、依赖或入口类时一起改)。\n" + // i18n:ignore(AI-workshop:给模型看的提示词)
        "- 写完用 mod_workshop_build 编译:默认返回 task_id,用 get_task_status(task_id, wait_seconds=60) 反复查;失败时 result.log_tail 是 Gradle 报错,照着改代码再编。同一个错误连改两轮还不过就停下来,把报错和判断告诉用户,不要无限重试。\n" + // i18n:ignore(AI-workshop:给模型看的提示词)
        "- 编译成功后 result.jar 是产物;装进实例用 mod_workshop_install(project, instance)。装进日常实例风险更高,先解释再执行。\n" + // i18n:ignore(AI-workshop:给模型看的提示词)
        "- 首次构建要下 JDK 与 Gradle(约 320 MB,几分钟),提前告诉用户;占硬盘多时用 mod_workshop_clean。\n" + // i18n:ignore(AI-workshop:给模型看的提示词)
        "- 不要承诺「一定能做出复杂模组」:带界面/渲染/mixin 的功能要如实说可能编不过。"; // i18n:ignore(AI-workshop:给模型看的提示词)
}
