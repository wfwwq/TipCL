// AI-workshop：模组工坊 5 个工具的 schema。 // i18n:ignore-file(工具描述是给模型看的,不上界面)
//
// 工具（风险分级登记在 AiToolTypes.cs 的 ToolMeta.ALL）：
//   mod_workshop_info    只读(read, low)              支持组合 / 工具链 / 工程 / 占用
//   mod_workshop_create  写(write_local, medium)      建工程骨架（不联网、不编译）
//   mod_workshop_build   写(write_local, medium, 长任务) 起一次 Gradle 构建，返回 task_id
//   mod_workshop_install 写(write_local, high)        把产物装进实例（复用 install_local_mod 的校验与检查点）
//   mod_workshop_clean   删除类(delete, high)         清工程 / 清工具链（JDK 与 Gradle）
using System.Collections.Generic;
using TipCL.Core;

namespace TipCL.Core.Launcher.Ai;

/// <summary>模组工坊工具的 schema 表。</summary>
public static class WorkshopSchemas
{
    public static readonly string[] TOOL_NAMES =
    {
        "mod_workshop_info", "mod_workshop_create", "mod_workshop_build", "mod_workshop_install", "mod_workshop_clean",
    };

    public static bool Handles(string name) => System.Array.IndexOf(TOOL_NAMES, name) >= 0;

    private const string SchemaJson = """
    [
    {"type":"function","function":{"name":"mod_workshop_info","description":"看模组工坊的现状:支持哪些「加载器 × MC 版本」组合、JDK 与 Gradle 工具链装了没有、已有哪些工程(上次构建结果与产出的 jar)、工坊占多少硬盘。要自己写模组、用户问能不能写模组、或要清理缓存之前先看这个","parameters":{"type":"object","properties":{}}}},
    {"type":"function","function":{"name":"mod_workshop_create","description":"在工坊里建一个模组工程骨架(不联网、不编译)。只支持 info 里列出的组合;建好后用 fs_write 改 src/main/java 下的源码,再用 mod_workshop_build 编译。mod_id 用小写字母/数字/下划线(如 my_first_mod)","parameters":{"type":"object","properties":{"loader":{"type":"string","description":"fabric / forge / neoforge"},"mc_version":{"type":"string","description":"如 1.20.1,必须是 info 里列出的版本"},"mod_id":{"type":"string","description":"小写字母/数字/下划线,以字母开头,2–64 位"},"name":{"type":"string","description":"显示名,可空(默认用 mod_id)"},"description":{"type":"string","description":"模组简介,会写进元数据"},"overwrite":{"type":"boolean","description":"工程已存在时是否删掉重建,默认 false"}},"required":["loader","mc_version","mod_id"]}}},
    {"type":"function","function":{"name":"mod_workshop_build","description":"编译工坊里的工程:第一次会自动下载 JDK 与 Gradle(约 190 MB + 130 MB,要几分钟),之后复用缓存。默认立刻返回 task_id,用 get_task_status(task_id, wait_seconds=60) 轮询;结束后 result 里有 ok / jar / log_tail。编译失败时 log_tail 就是 Gradle 的报错,照着改源码再编","parameters":{"type":"object","properties":{"project":{"type":"string","description":"mod_id"},"wait":{"type":"boolean","description":"true = 最多等 60 秒再返回;默认 false 立刻返回 task_id"}},"required":["project"]}}},
    {"type":"function","function":{"name":"mod_workshop_install","description":"把工坊工程编译出来的 jar 装进指定实例的 mods(默认用上一次成功的产物)。会先校验 jar 里的加载器元数据,加载器和实例不匹配直接拒绝;同 id 旧 jar 先备份,可回滚","parameters":{"type":"object","properties":{"project":{"type":"string","description":"mod_id"},"instance":{"type":"string","description":"目标实例名"},"jar":{"type":"string","description":"可选,指定别的 jar 绝对路径;默认上次构建产物"}},"required":["project","instance"]}}},
    {"type":"function","function":{"name":"mod_workshop_clean","description":"清理工坊占的硬盘:what=projects 删工程与产物,toolchain 删 JDK 与 Gradle(下次构建会重下),all 全清。只动工坊自己的目录","parameters":{"type":"object","properties":{"what":{"type":"string","description":"projects / toolchain / all,默认 all"}},"required":["what"]}}}
    ]
    """;

    public static List<object> Schemas() => Py.ListOr(PyJson.Loads(SchemaJson));
}
