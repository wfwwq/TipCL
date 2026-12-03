// AI-timemachine:ToolRunner 里时光机 5 个工具的分发(实现在 TimeMachineTools)。
// i18n:ignore-file —— 这里的中文只在回给模型的错误信息里。
//
// 这里只多管一件 TimeMachineTools 管不了的事:写存档之前看游戏是不是正在运行。
// 游戏开着时存档还在被写:回滚会被游戏下一次自动保存盖掉,region 文件也可能写坏,
// 所以 rollback_operations / undo_rollback 一律拒绝(needs_game_closed),让模型请用户先退出游戏。
// 读取与预览不拦:预览只读 Head,游戏在跑时看到的就是当前状态。
using System.Threading;
using System.Threading.Tasks;

namespace TipCL.Core.Launcher.Ai;

public sealed partial class ToolRunner
{
    private async Task<object?> TimeMachineAsync(string name, PyDict args, CancellationToken ct)
    {
        if (TimeMachineTools.IsWriteTool(name) && TimeMachineTools.GameRunningProbe())
        {
            return ToolErr(name, TimeMachineTools.NeedsGameClosed,
                "游戏正在运行，存档还在被写入：请先退出游戏，再回滚或撤销回滚", "");
        }
        return await Task.Run(() => TimeMachineTools.Run(name, args, Instance), ct).ConfigureAwait(false);
    }
}
