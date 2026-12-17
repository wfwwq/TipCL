// M4-H P5:AI 工具表(OpenAI 兼容的 function schema)。
//
// 与 Windows 版的关系:名字、描述、参数形状**与参考版保持一致**(照 src/TipCL/Core/Launcher/Ai/AiData.cs 的
// TOOL_SCHEMAS_JSON),只去掉 Linux 侧没有落地能力的条目(tune_jvm / backup_save / dispatch_subagent /
// read_artifact 等),不写「点了会报未知工具」的假条目 —— 与 P7 的「逐项判定」同一口径。
// 解析入口与 Windows 相同:PyJson.Loads(见 Tools.Schemas)。
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using TipCL.Core;
using TipCL.Core.Launcher;
using TipCL.Core.Plugins;

namespace TipCL.Core.Launcher.Ai;

/// <summary>工具表:名称、schema、文案、参数解析、执行。</summary>
public static class Tools
{
    /// <summary>
    /// 原始 schema(JSON 数组,OpenAI function calling 形状)。分成多段拼接只是为了可读:
    /// 每段都是完整的 `{...}` 对象字面量,拼起来仍是合法 JSON(由 Tools_SchemasAreValidJson 测试锁定)。
    /// </summary>
    private static readonly string[] SchemaChunks =
    {
        """
        [
        {"type":"function","function":{"name":"ask_user","description":"向用户弹出结构化选择题。需要用户选实例、加载器、搜到多个结果、冲突留哪个时必须用这个,不要只在文字里问。界面会自动加「其他」让用户自己填。没选完之前不要调用 install_*。用户选完后你必须立刻再调对应工具,不能结束。","parameters":{"type":"object","properties":{"title":{"type":"string","description":"可选,整组题的小标题"},"prompt":{"type":"string","description":"单题时的问题"},"allow_multiple":{"type":"boolean","description":"单题时是否可多选,默认 false"},"options":{"type":"array","description":"单题选项。每项可以是字符串,或 {id,label}","items":{"type":"object","properties":{"id":{"type":"string"},"label":{"type":"string"}}}},"questions":{"type":"array","description":"多题时用。每题 {id,prompt,allow_multiple,options:[{id,label}]},至少 2 个选项","items":{"type":"object"}}}}}},
        {"type":"function","function":{"name":"get_launcher_state","description":"查看实例、已装版本、Java、模组数量等当前状态","parameters":{"type":"object","properties":{}}}},
        {"type":"function","function":{"name":"list_instances","description":"列出全部实例","parameters":{"type":"object","properties":{}}}},
        {"type":"function","function":{"name":"list_installed_versions","description":"列出某实例已安装的游戏版本","parameters":{"type":"object","properties":{"instance":{"type":"string","description":"实例名,空则用默认"}}}}},
        {"type":"function","function":{"name":"search_versions","description":"查 Minecraft 版本；指定 loader 时，query 填完整游戏版本，返回可安装构件 ID 和推荐项（无推荐时由用户选择）","parameters":{"type":"object","properties":{"query":{"type":"string","description":"如 1.20.1 或 25w"},"kind":{"type":"string","description":"release / snapshot / all"},"loader":{"type":"string","description":"可选：Fabric / Forge / Quilt / NeoForge / OptiFine / LiteLoader"}},"required":["query"]}}},
        """,
        """
        {"type":"function","function":{"name":"search_mods","description":"搜索模组(支持中文名)。同一轮用户请求只调用一次;搜完必须 ask_user 让用户选,禁止换词再搜。","parameters":{"type":"object","properties":{"query":{"type":"string"},"source":{"type":"string","description":"全部 / Modrinth / CurseForge"}},"required":["query"]}}},
        {"type":"function","function":{"name":"search_modpacks","description":"搜索整合包(支持中文名)。同一轮只调用一次,搜完 ask_user,禁止换词再搜。","parameters":{"type":"object","properties":{"query":{"type":"string"},"source":{"type":"string","description":"全部 / Modrinth / CurseForge"}},"required":["query"]}}},
        {"type":"function","function":{"name":"search_content","description":"搜索光影 / 资源包 / 数据包(支持中文名)。装之前先用它拿 slug 或 id。","parameters":{"type":"object","properties":{"kind":{"type":"string","description":"shader / resourcepack / datapack"},"query":{"type":"string"},"source":{"type":"string","description":"全部 / Modrinth / CurseForge"}},"required":["kind","query"]}}},
        {"type":"function","function":{"name":"search_worlds","description":"搜索地图存档(CurseForge 世界)","parameters":{"type":"object","properties":{"query":{"type":"string"},"source":{"type":"string"}},"required":["query"]}}},
        {"type":"function","function":{"name":"list_mods","description":"列出实例已装模组(含禁用)","parameters":{"type":"object","properties":{"instance":{"type":"string"},"version":{"type":"string","description":"隔离版本用实际版本 ID；留空操作共享 mods 目录。"}}}}},
        {"type":"function","function":{"name":"get_java_list","description":"列出已安装 Java","parameters":{"type":"object","properties":{}}}},
        """,
        """
        {"type":"function","function":{"name":"install_game","description":"真正开始下载/安装 Minecraft。用户已选定版本后必须调用这个,否则不会下载。纯原版 loader 填「无」。","parameters":{"type":"object","properties":{"version":{"type":"string","description":"如 1.20.1"},"loader":{"type":"string","description":"无 / Fabric / Forge / Quilt / NeoForge / OptiFine / LiteLoader。纯原版必须填 无"},"loader_version":{"type":"string","description":"精确构件 ID，来自 search_versions 的 versions；请勿替换用户指定的版本"},"instance":{"type":"string"}},"required":["version"]}}},
        {"type":"function","function":{"name":"install_mod","description":"安装模组。优先传搜索结果里的 slug 或 id","parameters":{"type":"object","properties":{"name":{"type":"string","description":"显示名或 slug"},"instance":{"type":"string"},"source":{"type":"string"},"slug":{"type":"string"},"id":{"type":"string","description":"CurseForge 数字 id"}},"required":["name"]}}},
        {"type":"function","function":{"name":"install_modpack","description":"安装整合包。建议先 create_instance","parameters":{"type":"object","properties":{"name":{"type":"string"},"instance":{"type":"string"},"source":{"type":"string"},"slug":{"type":"string"},"id":{"type":"string"}},"required":["name"]}}},
        {"type":"function","function":{"name":"install_shader","description":"安装光影包","parameters":{"type":"object","properties":{"name":{"type":"string"},"instance":{"type":"string"},"source":{"type":"string"},"slug":{"type":"string"}},"required":["name"]}}},
        {"type":"function","function":{"name":"install_resourcepack","description":"安装资源包","parameters":{"type":"object","properties":{"name":{"type":"string"},"instance":{"type":"string"},"source":{"type":"string"},"slug":{"type":"string"}},"required":["name"]}}},
        {"type":"function","function":{"name":"install_datapack","description":"安装数据包","parameters":{"type":"object","properties":{"name":{"type":"string"},"instance":{"type":"string"},"source":{"type":"string"},"slug":{"type":"string"}},"required":["name"]}}},
        {"type":"function","function":{"name":"install_world","description":"安装地图存档到实例的 saves","parameters":{"type":"object","properties":{"name":{"type":"string"},"instance":{"type":"string"},"source":{"type":"string"},"slug":{"type":"string"},"id":{"type":"string","description":"CurseForge 数字 id"}},"required":["name"]}}},
        """,
        """
        {"type":"function","function":{"name":"create_instance","description":"新建隔离实例,装整合包前建议先建","parameters":{"type":"object","properties":{"name":{"type":"string"}},"required":["name"]}}},
        {"type":"function","function":{"name":"delete_instance","description":"删除整个实例(危险)","parameters":{"type":"object","properties":{"name":{"type":"string"}},"required":["name"]}}},
        {"type":"function","function":{"name":"delete_mod","description":"删除模组文件","parameters":{"type":"object","properties":{"filename":{"type":"string"},"instance":{"type":"string"},"version":{"type":"string","description":"隔离版本用实际版本 ID；留空操作共享 mods 目录。"}},"required":["filename"]}}},
        {"type":"function","function":{"name":"disable_mod","description":"禁用模组(改名为 .disabled,可恢复)","parameters":{"type":"object","properties":{"filename":{"type":"string"},"instance":{"type":"string"},"version":{"type":"string","description":"隔离版本用实际版本 ID；留空操作共享 mods 目录。"}},"required":["filename"]}}},
        {"type":"function","function":{"name":"enable_mod","description":"重新启用已禁用模组","parameters":{"type":"object","properties":{"filename":{"type":"string"},"instance":{"type":"string"},"version":{"type":"string","description":"隔离版本用实际版本 ID；留空操作共享 mods 目录。"}},"required":["filename"]}}},
        {"type":"function","function":{"name":"download_java","description":"下载 Adoptium Java","parameters":{"type":"object","properties":{"major":{"type":"string","description":"8 / 11 / 17 / 21"}},"required":["major"]}}},
        {"type":"function","function":{"name":"launch_game","description":"启动游戏。不填则用默认实例和已装版本","parameters":{"type":"object","properties":{"instance":{"type":"string"},"version":{"type":"string"},"username":{"type":"string"},"memory_mb":{"type":"integer"}}}}},
        """,
        // AI-new-features:实例升级 / 启动前预检 / 服务器管理 / 按硬件推荐光影 / 导出诊断报告(实现见 ToolRunner.NewFeatures.cs)
        """
        {"type":"function","function":{"name":"plan_instance_upgrade","description":"升级整合包/实例前先出计划(只读,联网):逐个检查已装模组在 Modrinth/CurseForge 上有没有目标 MC 版本+加载器的版本,列出可升级/缺失/替代建议/前置变化。用户说「升级到 1.21」时先调它","parameters":{"type":"object","properties":{"instance":{"type":"string"},"target_version":{"type":"string","description":"目标 MC 版本,如 1.21.1"},"loader":{"type":"string","description":"目标加载器 fabric / forge / neoforge / quilt,空则沿用当前"}},"required":["target_version"]}}},
        {"type":"function","function":{"name":"apply_instance_upgrade","description":"按升级计划执行升级。默认复制为新实例再升级(原实例与存档不动):复制 config/存档及当前复制规则选中的可选内容 → 装目标版本与加载器 → 下载升级后的模组,跳过目标版本没有的。先 plan_instance_upgrade 给用户看清单再调","parameters":{"type":"object","properties":{"instance":{"type":"string"},"target_version":{"type":"string"},"loader":{"type":"string"},"loader_version":{"type":"string","description":"可选，须同时指定 loader。使用 search_versions 返回的精确构件 ID，不会自动换版"},"new_name":{"type":"string","description":"新实例名,空则用「原名-目标版本」"},"in_place":{"type":"boolean","description":"原地升级(危险,只在用户明确要求时用),默认 false"},"skip":{"type":"array","items":{"type":"string"},"description":"不处理的模组文件名"}},"required":["target_version"]}}},
        {"type":"function","function":{"name":"preflight_check","description":"启动前预检(只读):Java 版本与 MC 是否匹配、缺前置模组、加载器不匹配、分配内存超过物理内存、磁盘空间、依赖库缺失。启动前或修完问题后复核用","parameters":{"type":"object","properties":{"instance":{"type":"string"},"version":{"type":"string","description":"要启动的版本 id,空则自动挑"},"memory_mb":{"type":"integer"},"java":{"type":"string","description":"java 可执行文件,空则自动选择"}}}}},
        {"type":"function","function":{"name":"list_servers","description":"列出实例游戏内「多人游戏」里的服务器(servers.dat)","parameters":{"type":"object","properties":{"instance":{"type":"string"}}}}},
        {"type":"function","function":{"name":"add_server","description":"把服务器加到实例的多人游戏列表(写 servers.dat)","parameters":{"type":"object","properties":{"instance":{"type":"string"},"name":{"type":"string","description":"显示名"},"address":{"type":"string","description":"地址,可带端口,如 mc.example.com:25565"},"port":{"type":"integer"}},"required":["address"]}}},
        {"type":"function","function":{"name":"remove_server","description":"从多人游戏列表里删掉一台服务器(按 list_servers 的 index,或按地址)","parameters":{"type":"object","properties":{"instance":{"type":"string"},"index":{"type":"integer"},"address":{"type":"string"}}}}},
        {"type":"function","function":{"name":"ping_server","description":"查询 Minecraft 服务器状态(联网只读):延迟、在线人数、版本、MOTD。可传地址,或传 instance+index 查列表里的服务器","parameters":{"type":"object","properties":{"address":{"type":"string"},"port":{"type":"integer"},"instance":{"type":"string"},"index":{"type":"integer"},"timeout_ms":{"type":"integer","description":"超时,默认 5000"}}}}},
        {"type":"function","function":{"name":"recommend_shaders","description":"按本机显卡/内存和实例的光影加载器(Iris/Oculus/OptiFine)给光影或资源包分低/中/高配推荐(只读,联网)。用户问「我的电脑适合什么光影」时用","parameters":{"type":"object","properties":{"kind":{"type":"string","description":"shader / resourcepack,默认 shader"},"query":{"type":"string","description":"搜索词,可空"},"instance":{"type":"string"},"source":{"type":"string"}}}}},
        {"type":"function","function":{"name":"export_diagnostic_report","description":"把本次崩溃排查的摘要、日志关键片段、实例/模组清单、硬件摘要导出成 zip 或 markdown(敏感信息自动打码),方便发给别人求助","parameters":{"type":"object","properties":{"instance":{"type":"string"},"dest_dir":{"type":"string","description":"导出目录,空则放数据目录下 diagnostics/"},"format":{"type":"string","description":"zip / md,默认 zip"}}}}},
        """,
        """
        {"type":"function","function":{"name":"diagnose_launch","description":"分析启动失败:规则扫 latest.log 和崩溃报告","parameters":{"type":"object","properties":{"instance":{"type":"string"}}}}},
        {"type":"function","function":{"name":"scan_mod_conflicts","description":"扫描模组冲突、缺依赖、加载器不匹配","parameters":{"type":"object","properties":{"instance":{"type":"string"}}}}},
        {"type":"function","function":{"name":"inspect_mod","description":"解析单个模组 jar 的元数据","parameters":{"type":"object","properties":{"filename":{"type":"string"},"instance":{"type":"string"}},"required":["filename"]}}},
        {"type":"function","function":{"name":"list_mod_configs","description":"列出实例 config 下的配置文件","parameters":{"type":"object","properties":{"instance":{"type":"string"},"prefix":{"type":"string","description":"子目录或文件名前缀"}}}}},
        {"type":"function","function":{"name":"read_mod_config","description":"读取某个配置文件","parameters":{"type":"object","properties":{"path":{"type":"string","description":"相对 config/ 的路径"},"instance":{"type":"string"}},"required":["path"]}}},
        {"type":"function","function":{"name":"write_mod_config","description":"写入配置文件(会先备份 .bak)","parameters":{"type":"object","properties":{"path":{"type":"string"},"content":{"type":"string","description":"完整文件内容"},"instance":{"type":"string"}},"required":["path","content"]}}},
        {"type":"function","function":{"name":"update_plan","description":"维护本次任务的待办清单并在界面展示。三步以上的活先出计划再动手;每次更新都传完整清单,状态只能是 pending / in_progress / completed。","parameters":{"type":"object","properties":{"items":{"type":"array","description":"完整待办列表","items":{"type":"object","properties":{"title":{"type":"string","description":"这一步要干什么"},"status":{"type":"string","description":"pending / in_progress / completed"}}}}},"required":["items"]}}},
        {"type":"function","function":{"name":"remember","description":"把一条长期有效的事实记到记忆里(用户偏好、常用实例、踩过的坑)","parameters":{"type":"object","properties":{"text":{"type":"string","description":"要记住的内容"}},"required":["text"]}}},
        {"type":"function","function":{"name":"forget","description":"忘掉一条之前记住的内容(按关键词匹配)","parameters":{"type":"object","properties":{"text":{"type":"string","description":"要忘掉的关键词"}},"required":["text"]}}},
        {"type":"function","function":{"name":"read_artifact","description":"回读之前被存盘的超长工具结果。传结果摘要里给的文件名","parameters":{"type":"object","properties":{"artifact_id":{"type":"string","description":"如 20261112-133000-ab12cd34.txt"},"offset":{"type":"integer","description":"起始行(0 起)"},"limit":{"type":"integer","description":"读取行数,默认 200"}},"required":["artifact_id"]}}},
        {"type":"function","function":{"name":"dispatch_subagent","description":"派发一个独立的子任务给只读子代理去跑(查状态、搜资料、读日志、扫冲突这类),子代理跑完把结论带回来。多步骤的调研活用它,别把主对话搞成一长串中间步骤","parameters":{"type":"object","properties":{"task":{"type":"string","description":"要它干什么,一句话说清"},"context":{"type":"string","description":"相关背景(实例名、版本、已知线索),可选"}},"required":["task"]}}},
        """,
        // AI-timemachine:时光机(§14 / 混合方案 §10)。实现在 TimeMachineTools.cs,分发在 ToolRunner.TimeMachine.cs,
        // 确认卡预览在 TimeMachinePreview.cs。写工具的游戏运行中拒绝是 needs_game_closed。
        """
        {"type":"function","function":{"name":"list_world_sessions","description":"时光机：列出某个实例或存档的时间线会话（每次玩游戏的记录）。返回会话 id、起止时间、来源（SnapshotDiff=快照自动识别 / CompanionLog=伴生模组精确记录）、健康状态、操作数；version 字段标出存档在哪个版本的隔离目录（空=实例根目录）。不知道有哪些世界或会话时先调它。","parameters":{"type":"object","properties":{"instance":{"type":"string","description":"实例名，空则用当前实例"},"world":{"type":"string","description":"存档（世界）名，空则列该实例所有存档"},"version":{"type":"string","description":"版本隔离时填版本号，只看该版本游戏目录里的存档；空则实例根目录与所有隔离版本一起列"}}}}},
        {"type":"function","function":{"name":"list_operations","description":"时光机：列出可回滚的操作（建造、农田、挖掘……）。返回 id（形如 会话id#操作id，回滚时原样传回）、名字、类别、块数、包围盒、来源、置信度、玩家、起止时间、所在存档与版本。置信度 Low 是自动识别或未记录的变化，建议先预览再回滚。","parameters":{"type":"object","properties":{"instance":{"type":"string","description":"实例名，空则用当前实例"},"world":{"type":"string","description":"存档（世界）名，空则在所有存档里找"},"version":{"type":"string","description":"版本隔离时填版本号；空则在实例根目录与所有隔离版本里找"},"session":{"type":"string","description":"list_world_sessions 返回的会话 id，空则列所有会话"}}}}},
        {"type":"function","function":{"name":"preview_rollback","description":"时光机：只读预览（不写盘）——回滚这些操作会写回多少方块、实体区块、玩家数据文件，多少已经是目标状态、多少冲突（分方块/实体/文件）、影响多少区块，mode=force 时会覆盖多少处后来的改动，是否会改写玩家数据（背包/level.dat），并列出前 10 条方块冲突。真正回滚前必须先调它，把冲突怎么处理、会不会动背包告诉用户。","parameters":{"type":"object","properties":{"instance":{"type":"string","description":"实例名，空则用当前实例"},"world":{"type":"string","description":"存档（世界）名，空则从操作 id 自动定位"},"version":{"type":"string","description":"版本隔离时填版本号；空则自动定位，同名存档在多个版本目录里时会要求指定"},"operations":{"type":"array","items":{"type":"string"},"description":"list_operations 返回的操作 id 列表"},"mode":{"type":"string","description":"按哪种冲突处理来预览：skip（默认）/ force"}},"required":["operations"]}}},
        {"type":"function","function":{"name":"rollback_operations","description":"时光机：回滚指定的操作（写存档；每次都会弹确认卡由用户点确认，任何权限档位都一样）。先预览，再把整个存档备份成 zip，然后按 mode 写回。mode=force 会覆盖回滚之后玩家又改过的地方，只有用户明确同意才用。游戏运行中返回 needs_game_closed，请用户先退出游戏；时光机正在整理/回滚这个世界时返回 world_busy，稍后再试。返回写回数量与是否登记了撤销会话。","parameters":{"type":"object","properties":{"instance":{"type":"string","description":"实例名，空则用当前实例"},"world":{"type":"string","description":"存档（世界）名，空则从操作 id 自动定位"},"version":{"type":"string","description":"版本隔离时填版本号；空则自动定位，同名存档在多个版本目录里时会要求指定"},"operations":{"type":"array","items":{"type":"string"},"description":"list_operations 返回的操作 id 列表"},"mode":{"type":"string","description":"冲突处理：skip=跳过冲突（默认）/ force=连冲突一起覆盖（会丢掉后来的改动）"}},"required":["operations"]}}},
        {"type":"function","function":{"name":"undo_rollback","description":"时光机：撤销最近一次回滚——找到最近一次「回滚」会话并把它再回滚一次（写存档；每次都会弹确认卡由用户点确认，回滚前会整档备份）。游戏运行中返回 needs_game_closed，请用户先退出游戏；时光机正在整理/回滚时返回 world_busy。","parameters":{"type":"object","properties":{"instance":{"type":"string","description":"实例名，空则用当前实例"},"world":{"type":"string","description":"存档（世界）名，空则在所有存档里找最近一次回滚"},"version":{"type":"string","description":"版本隔离时填版本号；同名存档在多个版本目录里时必须指定"}}}}}
        ]
        """,
    };

    private static List<object>? _schemas;

    /// <summary>全部工具 schema(解析结果,供 Client.ChatStream 的 tools 参数用)。</summary>
    public static List<object> Schemas
    {
        get
        {
            List<object>? cached = _schemas;
            if (cached == null)
            {
                var sb = new StringBuilder();
                foreach (string chunk in SchemaChunks)
                {
                    sb.Append(Py.Strip(chunk)).Append('\n');
                }
                object parsed = PyJson.Loads(sb.ToString());
                cached = Py.ListOr(parsed);
                // AI-logs-fs:日志 / 文件 / 打开文件夹几个工具的 schema 放在自己的文件里(AiFsTools.SchemaJson),这里只接上
                cached.Add(PhoneTools.Schema());
                cached.AddRange(AiFsTools.Schemas());
                cached.AddRange(PerfSavesTools.Schemas()); // AI-perf-saves:卡顿优化 + 存档备份的 7 个工具
                // AI-acct-layout-mp:账号 / 皮肤 / 联机 / 排版 7 条(表数据在 AcctLayoutMpTools)
                cached.AddRange(AcctLayoutMpTools.AllSchemas());
                cached.AddRange(ModpackTools.Schemas()); // AI2-modpack:整合包制作 4 条(表数据在 ModpackTools)
                _schemas = cached;
            }
            var available = cached.Where(x => OptionalTools.Available(SchemaName(x))).ToList();
            if (DeveloperTools.Current is { } dev) available.AddRange(dev.Schemas());
            return available;
        }
    }

    /// <summary>工具名 → 中文标签(照 Windows 版 Tools._TOOL_LABELS)。</summary>
    /// <remarks>AI3-i18n:值是词表键,<see cref="Label"/> 返回前过 I18nCore.Tr ⇒ i18n-audit 按「运行时接线」计(标记见 tools/i18n-audit.py RUNTIME_TR_MARK)。</remarks>
    // i18n:runtime-tr-begin
    private static readonly Dictionary<string, string> Labels = new()
    {
        { "ask_user", "请你选一下" },
        { "get_launcher_state", "查启动器状态" },
        { "list_instances", "查实例列表" },
        { "list_installed_versions", "查已装版本" },
        { "search_versions", "搜版本" },
        { "search_mods", "搜模组" },
        { "search_modpacks", "搜整合包" },
        { "search_content", "搜内容" },
        { "search_worlds", "搜地图" },
        { "list_mods", "查模组列表" },
        { "get_java_list", "查 Java 列表" },
        { "install_game", "装游戏" },
        { "install_mod", "装模组" },
        { "install_modpack", "装整合包" },
        { "install_shader", "装光影" },
        { "install_resourcepack", "装资源包" },
        { "install_datapack", "装数据包" },
        { "install_world", "装地图" },
        { "download_java", "下载 Java" },
        { "launch_game", "启动游戏" },
        { "create_instance", "新建实例" },
        { "delete_instance", "删除实例" },
        { "delete_mod", "删除模组" },
        { "disable_mod", "禁用模组" },
        { "enable_mod", "启用模组" },
        { "diagnose_launch", "诊断启动" },
        { "scan_mod_conflicts", "扫模组冲突" },
        { "inspect_mod", "检查模组" },
        { "list_mod_configs", "查模组配置" },
        { "read_mod_config", "读配置" },
        { "write_mod_config", "改配置" },
        { "update_plan", "更新计划" },
        { "remember", "记住" },
        { "forget", "忘掉" },
        { "read_artifact", "读文件" },
        { "dispatch_subagent", "派发子任务" },
        // AI-logs-fs / AI-new-features 的标签已搬到 I18nUxLabels(AI2-i18n-ux:走词表)
    };

    /// <summary>带参数时更好读的标签模板(照 Windows 版 Tools._FMT)。</summary>
    private static readonly Dictionary<string, string> Formats = new()
    {
        { "install_game", "安装游戏 {version} {loader} → {instance}" },
        { "install_mod", "安装模组 {name} → {instance}" },
        { "install_modpack", "安装整合包 {name} → {instance}" },
        { "install_shader", "安装光影 {name} → {instance}" },
        { "install_resourcepack", "安装资源包 {name} → {instance}" },
        { "install_datapack", "安装数据包 {name} → {instance}" },
        { "install_world", "安装地图 {name} → {instance}" },
        { "download_java", "下载 Java {major}" },
        { "launch_game", "启动 {version} @ {instance}" },
        { "create_instance", "新建实例 {name}" },
        { "delete_instance", "删除实例 {name}(不可恢复)" },
        { "delete_mod", "删除模组 {filename} @ {instance}" },
        { "disable_mod", "禁用模组 {filename} @ {instance}" },
        { "enable_mod", "启用模组 {filename} @ {instance}" },
        { "write_mod_config", "改配置 {path} @ {instance}" },
        { "search_mods", "搜模组「{query}」" },
        { "search_modpacks", "搜整合包「{query}」" },
        { "search_content", "搜内容「{query}」" },
        { "search_worlds", "搜地图「{query}」" },
        { "search_versions", "搜版本「{query}」" },
        { "inspect_mod", "检查模组 {filename}" },
        { "read_mod_config", "读配置 {path}" },
        // AI-logs-fs / AI-new-features 的模板已搬到 I18nUxLabels(AI2-i18n-ux:走词表)
    };
    // i18n:runtime-tr-end

    /// <summary>是否写操作(风险分级非只读)。</summary>
    public static bool IsWriteTool(string name) => ToolMeta.Get(name) is { @readonly: false };

    /// <summary>工具的中文标签;args 非空时按模板带出参数。</summary>
    public static string Label(string name, PyDict? args = null)
    {
        string key = name ?? "";
        if (PerfSavesPreview.Label(key, args) is { } perfSavesLabel)
        {
            return perfSavesLabel; // AI-perf-saves:这几个工具的标签走词表(I18nCore.Tr)
        }
        if (TimeMachinePreview.Label(key, args) is { } timeMachineLabel)
        {
            return timeMachineLabel; // AI-timemachine:时光机 5 个工具的标签走词表
        }
        // AI-acct-layout-mp:本包工具的标签与模板在 AcctLayoutMpTools
        if (AcctLayoutMpTools.Label(key, args) is { } extraLabel)
        {
            return extraLabel;
        }
        if (ModpackPreview.Label(key, args) is { } modpackLabel)
        {
            return modpackLabel; // AI2-modpack:整合包工具的标签走词表(I18nCore.Tr)
        }
        if (DeveloperTools.Current?.Label(key, args) is { } modDevLabel)
        {
            return modDevLabel; // AI2-moddev-mcp:本包工具的标签走词表(I18nCore.Tr)
        }
        // AI2-i18n-ux:上一轮新增工具的标签走词表(I18nUxLabels);老工具的中文标签在返回前也过一遍 I18nCore.Tr
        if (I18nUxLabels.Label(key, args) is { } i18nUxLabel)
        {
            return i18nUxLabel;
        }
        if (args != null && Formats.TryGetValue(key, out string? fmt))
        {
            string filled = FillTemplate(I18nCore.Tr(fmt), args);
            if (filled.Length > 0)
            {
                return filled;
            }
        }
        return Labels.TryGetValue(key, out string? label) ? I18nCore.Tr(label) : key;
    }

    private static string FillTemplate(string fmt, PyDict args)
    {
        string result = fmt;
        int at = 0;
        while (true)
        {
            int open = result.IndexOf('{', at);
            if (open < 0)
            {
                break;
            }
            int close = result.IndexOf('}', open + 1);
            if (close < 0)
            {
                break;
            }
            string field = result.Substring(open + 1, close - open - 1);
            string value = Py.S(args.Get(field));
            if (value.Length == 0)
            {
                // 参数缺失就整条回落成通用标签(不要产出「安装模组 {name}」这种半成品)
                return "";
            }
            result = result.Substring(0, open) + value + result.Substring(close + 1);
            at = open + value.Length;
        }
        // 模板里没被替换的可选占位(如 {loader})直接删掉
        return result.Replace("  ", " ").Trim();
    }

    /// <summary>从 schema 里取工具名(供页面显示与测试断言)。</summary>
    public static string SchemaName(object schema)
    {
        if (schema is not PyDict outer)
        {
            return "";
        }
        PyDict function = Py.D(outer.Get("function"));
        return Py.S(function.Get("name"));
    }

    /// <summary>全部工具名(声明顺序)。</summary>
    public static List<string> Names()
    {
        var names = new List<string>();
        foreach (object schema in Schemas)
        {
            string name = SchemaName(schema);
            if (name.Length > 0)
            {
                names.Add(name);
            }
        }
        return names;
    }

    /// <summary>按需选工具时扫描的消息条数(与 Windows 版 Tools._selection_text 的 lastN = 12 对齐)。</summary>
    private const int SelectionWindow = 12;

    /// <summary>单条消息参与匹配时的截断长度(与 Windows 版 Tools._selection_text 的 limitPer = 4000 对齐)。</summary>
    private const int SelectionCharsPerMessage = 4000;

    /// <summary>
    /// AI5-C3(方案 1b):按离线回放量出来的漏选补的**口语说法**。
    /// 逐条依据与数据见 progress/AI5-C3.md,探针在 tools/ai-tool-selection-probe:
    /// 补词前典型集 17.9/百回合、口语变体集 41.7/百回合;补词后见报告。
    /// 只补关键词(不动 CORE_TOOLS —— 那是方案 1a,本轮没选),也不动 ACTION_RE/QUESTION_RE
    /// (命令判定放大到窗口会把写工具全带上,tools token 从 +2.3% 涨到 +9.1%,见 progress/AI5-C1.md)。
    /// </summary>
    private static readonly (string[] keys, string[] extra)[] C3Keywords =
    {
        // 「禁用 / 启用」之外的口语:disable_mod 是回放里漏选最多的工具
        (new[] { "停用", "别加载", "不加载", "模组关掉", "关掉这个模组" },
            new[] { "disable_mod", "enable_mod", "list_mods" }),
        // 「卸载 / 移除」之外的两个最常见说法
        (new[] { "卸了", "卸掉" }, new[] { "delete_mod", "disable_mod", "enable_mod" }),
        // 导出诊断报告:口语里是「发给…」「发到群里」「发我一份」,表里只收了「导出报告 / 发给别人」
        (new[] { "发到群里", "发给群里", "发给作者", "发给开发", "发给管理员", "发我一份", "发你一份", "发给我一份", "整理一份", "整理一下发", "导出一下" },
            new[] { "export_diagnostic_report" }),
        // 文件读写:口语里是「建个文件」「写个说明」,表里只收了「写文件 / 文件内容」
        (new[] { "建个文件", "写个说明", "写点说明", "写进文件", "存到文件", "保存到文件" },
            new[] { "fs_list", "fs_read", "fs_write" }),
        // 看 jar:口语里是「是什么模组」「装的是哪个版本」
        (new[] { "是什么模组", "哪个模组", "这个 jar", "这个jar", "jar 是什么", "装的是哪个版本", "装的哪个版本" },
            new[] { "inspect_mod", "list_mods" }),
        // Java:口语里是「运行环境」,表里只收了「运行时」
        (new[] { "运行环境", "运行库", "java 环境" }, new[] { "get_java_list", "download_java" }),
        // 卡顿:表里有「卡顿 / 很卡 / 好卡」,但没有单独一个「卡」——「有点卡」「一卡一卡」都命中不了。
        // SH-1 的 Windows 侧(ExtraTools.Keywords)连「好卡」都没有,那边要同样补一次(不在本树)。
        (new[] { "卡" }, new[] { "get_system_info", "diagnose_lag", "tune_jvm" }),
    };

    /// <summary>
    /// 按对话内容挑选要暴露给模型的工具(照 Windows 版 Tools.SelectToolSchemas):
    /// 常驻 CORE_TOOLS 一定带;按最近 12 条 user/tool 消息里的用词命中 KEYWORD_TOOLS;
    /// 写操作不在关键词表里时,只有**本轮**用户话像在下命令才带(纯提问不给写工具,减少误装)。
    /// </summary>
    public static List<object> SelectToolSchemas(List<object> messages, string? userText = null, bool forceAll = false)
    {
        var allowed = new HashSet<string>(AiData.CORE_TOOLS);
        // AI5-C1:关键词命中扫的是最近 12 条 user / tool 消息(带上一轮的意图),
        // 但「这一轮是不是在下命令」只看本轮用户话 —— 理由与实测见 progress/AI5-C1.md
        string text = userText ?? SelectionText(messages);
        string turnText = userText ?? LastUserText(messages);
        foreach ((string[] keys, string[] extra) in AiData.KEYWORD_TOOLS.Concat(AcctLayoutMpTools.Keywords).Concat(C3Keywords))
        {
            foreach (string key in keys)
            {
                if (text.Contains(key, System.StringComparison.OrdinalIgnoreCase))
                {
                    foreach (string name in extra)
                    {
                        allowed.Add(name);
                    }
                    break;
                }
            }
        }
        bool action = System.Text.RegularExpressions.Regex.IsMatch(turnText, AiData.ACTION_RE);
        bool question = System.Text.RegularExpressions.Regex.IsMatch(turnText, AiData.QUESTION_RE);
        // 上一步的工具结果被存成文件了(太长):这时才把 read_artifact 给它,平时不占位
        foreach (object m in messages)
        {
            string content = m is PyDict d ? Py.S(d.Get("content")) : "";
            if (content.Contains("cache/ai_results/") || content.Contains("[结果过长"))
            {
                allowed.Add("read_artifact");
                break;
            }
        }
        var result = new List<object>();
        foreach (object schema in Schemas)
        {
            string name = SchemaName(schema);
            if (name.Length == 0)
            {
                continue;
            }
            if (forceAll || allowed.Contains(name))
            {
                result.Add(schema);
                continue;
            }
            // 写操作不在关键词表里时:只有明确下命令才带(纯提问不给写工具,减少误装)
            if (!ToolMeta.Get(name)!.@readonly && action && !question)
            {
                result.Add(schema);
            }
        }
        // 插件注册的 AI 工具:只出现一次(按名字去重),不看关键词 —— 插件自己决定它常驻。
        // 子代理只读过滤在 AiAgent.FilterSubagentTools 里另做,这里不做第二套判据。
        foreach (object schema in PluginTools.Schemas())
        {
            string name = SchemaName(schema);
            if (name.Length > 0 && result.All(s => SchemaName(s) != name))
            {
                result.Add(schema);
            }
        }
        return result;
    }

    /// <summary>
    /// 「这一轮是不是在下命令」的判定文本:只看最后一条用户消息。
    /// 命令 / 提问是**本轮**的属性,拿上一轮的话来判断会让「再来一个」这种续话把 33 个写工具全带上
    /// (实测:单轮 tools 从约 2.6k token 涨到约 9.7k);关键词命中那边才需要扫窗口。
    /// </summary>
    private static string LastUserText(List<object> messages)
    {
        for (int i = messages.Count - 1; i >= 0; i--)
        {
            if (messages[i] is not PyDict message)
            {
                continue;
            }
            if (Py.S(message.Get("role")) == "user")
            {
                return Py.S(message.Get("content"));
            }
        }
        return "";
    }

    /// <summary>
    /// 选工具时用来匹配关键词的文本:聚合**最近 12 条** user / tool 消息(照 Windows 版 Tools._selection_text)。
    /// 只看最后一条用户消息会丢掉上一轮的意图:第一轮说「装个光影包」、第二轮只说「再来一个」时,
    /// 第二轮会因为最后一句话里没有关键词而漏发 install_shader 这类工具(见 AI5-C1 与场景 19)。
    /// 每条消息截断到 4000 字,免得超长的工具结果把匹配文本(以及后面顺带的匹配开销)撑大;
    /// 只看 user / tool 两类角色:系统提示和助手正文不是用户意图,不该决定带哪些工具。
    /// </summary>
    private static string SelectionText(List<object> messages)
    {
        var parts = new List<string>();
        for (int i = Math.Max(0, messages.Count - SelectionWindow); i < messages.Count; i++)
        {
            if (messages[i] is not PyDict message)
            {
                continue;
            }
            string role = Py.S(message.Get("role"));
            if (role != "user" && role != "tool")
            {
                continue;
            }
            parts.Add(Py.Slice(Py.S(message.Get("content")), null, SelectionCharsPerMessage));
        }
        return string.Join("\n", parts);
    }

    /// <summary>
    /// 解析模型给的工具参数(照 Windows 版 Tools.ParseArgs,含宽容模式):
    /// 优先严格 JSON;失败时按 `key: value` / `key=value` 粗扫(模型有时不写引号)。
    /// </summary>
    public static (PyDict? args, string err) ParseArgs(object? raw, string name = "")
    {
        if (raw == null)
        {
            return (new PyDict(), "");
        }
        if (raw is PyDict dict)
        {
            return (dict, "");
        }
        string text = Py.Strip(Py.S(raw));
        if (text.Length == 0)
        {
            return (new PyDict(), "");
        }
        try
        {
            object parsed = PyJson.Loads(text);
            if (parsed is PyDict ok)
            {
                return (ok, "");
            }
            return (null, "工具参数必须是 JSON 对象");
        }
        catch (System.Exception)
        {
            PyDict? loose = LooseKv(text);
            if (loose != null)
            {
                return (loose, "");
            }
            return (null, "工具参数不是合法 JSON");
        }
    }

    /// <summary>宽容解析:`{key: 值, other: "值"}` 这类没写引号的参数。</summary>
    private static PyDict? LooseKv(string text)
    {
        string body = Py.Strip(text, "{} \n\r\t");
        if (body.Length == 0)
        {
            return new PyDict();
        }
        var result = new PyDict();
        int found = 0;
        foreach (string part in Py.Split(body, ","))
        {
            string item = Py.Strip(part);
            int sep = item.IndexOf(':');
            if (sep <= 0)
            {
                sep = item.IndexOf('=');
            }
            if (sep <= 0)
            {
                continue;
            }
            string key = Py.Strip(Py.Strip(item.Substring(0, sep)), "\"'");
            string value = Py.Strip(item.Substring(sep + 1));
            if (key.Length == 0)
            {
                continue;
            }
            value = Py.Strip(Py.Strip(value), "\"'");
            if (value.Length == 0)
            {
                continue;
            }
            if (long.TryParse(value, out long l))
            {
                result[key] = l;
            }
            else if (value == "true" || value == "false")
            {
                result[key] = value == "true";
            }
            else
            {
                result[key] = value;
            }
            found++;
        }
        return found > 0 ? result : null;
    }

    /// <summary>是不是 ask_user(宿主据此决定「不进步骤组」)。</summary>
    public static bool IsAskTool(string name) => name == "ask_user";

    /// <summary>
    /// 从「可能是字典」的对象上取键(照 Windows 版 Agent.DGet)。
    /// Conflict.cs 是原样搬来的,里面按 Windows 的写法调 `Agent.DGet` —— Linux 侧 Agent 是会话类,
    /// 这个纯函数放这里更合适,搬来的文件只改了调用点。
    /// </summary>
    public static object? DGet(object? d, string key)
    {
        if (d is PyDict dict)
        {
            return dict.Get(key);
        }
        throw new AttributeError("'" + Py.TypeName(d) + "' object has no attribute 'get'");
    }

    /// <summary>
    /// 把模型给的 ask_user 参数归一成宿主能直接渲染的题面(照 Windows 版 Tools.NormalizeAskArgs):
    /// 支持单题(prompt/options)与多题(questions);选项可以是字符串或 {id,label};
    /// 自动补「其他」;选项不足 2 个时补「先不选」。
    /// </summary>
    public static PyDict NormalizeAskArgs(PyDict? args)
    {
        args ??= new PyDict();
        object? raw = args.Get("questions");
        List<object> questions = raw is List<object> list ? list : new List<object>();
        if (questions.Count == 0 && !Py.Truthy(raw))
        {
            questions.Add(PyDict.Of(
                "id", Py.Or(args.Get("id"), "q1"),
                "prompt", Py.Or(args.Get("prompt"), args.Get("title")),
                "allow_multiple", Py.Truthy(args.Get("allow_multiple")),
                "options", Py.Or(args.Get("options"), new List<object>())));
        }

        var normalized = new List<object>();
        for (int i = 0; i < questions.Count; i++)
        {
            PyDict question = Py.D(questions[i]);
            var options = new List<object>();
            int n = -1;
            foreach (object? item in Py.ListOr(question.Get("options")))
            {
                n++;
                string id;
                string label;
                if (item is string s)
                {
                    id = "opt_" + n;
                    label = Py.Strip(s);
                }
                else if (item is PyDict opt)
                {
                    id = Py.Str(Py.Or(opt.Get("id"), "opt_" + n));
                    label = Py.Strip(Py.Str(Py.Or(opt.Get("label"), opt.Get("name"), id)));
                }
                else
                {
                    continue;
                }
                if (label.Length > 0)
                {
                    options.Add(PyDict.Of("id", id, "label", label));
                }
            }
            if (!options.Any(o => Py.S(Py.D(o).Get("id")) == "other"
                    || Py.RStrip(Py.S(Py.D(o).Get("label")), "。.") is "其他" or "其它"))
            {
                options.Add(PyDict.Of("id", "other", "label", "其他"));
            }
            if (options.Count < 2)
            {
                options.Insert(0, PyDict.Of("id", "skip", "label", "先不选"));
            }
            normalized.Add(PyDict.Of(
                "id", Py.Str(Py.Or(question.Get("id"), "q" + (i + 1))),
                "prompt", Py.Str(Py.Or(question.Get("prompt"), question.Get("title"))),
                "allow_multiple", Py.Truthy(question.Get("allow_multiple")),
                "options", options));
        }

        if (normalized.Count == 0)
        {
            normalized.Add(PyDict.Of("id", "q1", "prompt", Py.Str(Py.Or(args.Get("prompt"), "请选择")),
                "allow_multiple", false,
                "options", new List<object> { PyDict.Of("id", "skip", "label", "先不选"), PyDict.Of("id", "other", "label", "其他") }));
        }
        return PyDict.Of("title", Py.S(args.Get("title")), "questions", normalized);
    }

    /// <summary>
    /// 把用户的选择归一成模型能读的结果(照 Windows 版 Tools.NormalizeAskAnswer)。
    /// `answered` 形状(宿主提供):`{ 题 id: {picked:[{id,label}]|ids:[...]|other_text:"..."} }`
    /// 或直接的字符串(用户自己填的)。返回 `{answers:{...}, summary:"题: 选项(补充:xxx)\n..."}`。
    /// </summary>
    public static PyDict NormalizeAskAnswer(List<object>? questions, object? answered)
    {
        if (answered == null || answered is string)
        {
            return PyDict.Of("answers", new PyDict(), "summary", Py.Str(answered), "text", Py.Str(answered));
        }
        PyDict given = Py.D(answered);
        // 宿主可能把选择装在 answers 里
        if (given.Get("answers") is PyDict inner)
        {
            given = inner;
        }

        var byId = new Dictionary<string, PyDict>();
        foreach (object? item in questions ?? new List<object>())
        {
            PyDict question = Py.D(item);
            string qid = Py.S(question.Get("id"));
            if (qid.Length > 0)
            {
                byId[qid] = question;
            }
        }

        var answers = new PyDict();
        var summary = new List<string>();
        foreach (KeyValuePair<string, object?> kv in given)
        {
            string qid = kv.Key;
            var ids = new List<string>();
            var labels = new List<string>();
            string other = "";
            if (kv.Value is PyDict pick)
            {
                other = Py.Strip(Py.S(kv.Value is PyDict p1 ? Py.Or(p1.Get("other_text"), p1.Get("other")) : ""));
                foreach (object? p in Py.ListOr(Py.Or(pick.Get("picked"), pick.Get("ids"))))
                {
                    if (p is PyDict one)
                    {
                        string id = Py.S(one.Get("id"));
                        ids.Add(id);
                        labels.Add(Py.Str(Py.Or(one.Get("label"), id)));
                    }
                    else if (p != null)
                    {
                        ids.Add(Py.Str(p));
                    }
                }
            }
            else if (kv.Value is List<object> picked)
            {
                foreach (object? p in picked)
                {
                    if (p is PyDict one)
                    {
                        string id = Py.S(one.Get("id"));
                        ids.Add(id);
                        labels.Add(Py.Str(Py.Or(one.Get("label"), id)));
                    }
                    else if (p != null)
                    {
                        ids.Add(Py.Str(p));
                    }
                }
            }
            else if (kv.Value != null)
            {
                ids.Add(Py.Str(kv.Value));
            }

            PyDict question = byId.TryGetValue(qid, out PyDict? q) ? q : new PyDict();
            var optionLabels = new Dictionary<string, string>();
            foreach (object? raw in Py.ListOr(question.Get("options")))
            {
                PyDict option = Py.D(raw);
                optionLabels[Py.S(option.Get("id"))] = Py.S(option.Get("label"));
            }
            if (labels.Count < ids.Count)
            {
                labels = ids.Select(id => optionLabels.TryGetValue(id, out string? label) && label.Length > 0 ? label : id).ToList();
            }
            if (other.Length > 0 && !ids.Contains("other"))
            {
                ids.Add("other");
                labels.Add(optionLabels.TryGetValue("other", out string? otherLabel) && otherLabel.Length > 0 ? otherLabel : "其他");
            }
            answers[qid] = PyDict.Of("ids", ids.Cast<object>().ToList(), "labels", labels.Cast<object>().ToList(), "other_text", other);

            string prompt = Py.S(Py.Or(question.Get("prompt"), qid));
            string read = string.Join(", ", labels.Where(x => x.Length > 0));
            if (read.Length == 0)
            {
                read = "(未选)";
            }
            if (other.Length > 0)
            {
                read += "(补充:" + other + ")";
            }
            summary.Add(prompt + ": " + read);
        }
        return PyDict.Of("answers", answers, "summary", string.Join("\n", summary));
    }

    /// <summary>异常 → 工具错误码(照 Windows 版 Tools.ClassifyException 的口径)。</summary>
    public static string ClassifyException(System.Exception ex) => ex switch
    {
        FileNotFoundError => "not_found",
        PermissionError => "permission_denied",
        TimeoutError => "timeout",
        TaskCancelled => "cancelled",
        TypeError => "bad_arguments",
        ValueError => "bad_arguments",
        System.IO.FileNotFoundException => "not_found",
        System.IO.DirectoryNotFoundException => "not_found",
        System.IO.IOException => "io_error",
        HTTPError => "upstream_error",
        NetError => "upstream_error",
        _ => "unknown",
    };

    /// <summary>错误码 → 小白能懂的话(照 Windows 版 Tools._ERROR_READABLE)。</summary>
    private static readonly Dictionary<string, string> ErrorReadable = new()
    {
        { "bad_arguments", "工具参数不合适" },
        { "not_found", "目标不存在" },
        { "permission_denied", "没有权限执行" },
        { "timeout", "执行超时" },
        { "cancelled", "已被用户停止" },
        { "io_error", "读写文件失败" },
        { "upstream_error", "上游服务出错" },
        { "unknown", "执行失败" },
    };

    public static string ErrorText(string code)
        => ErrorReadable.TryGetValue(code ?? "", out string? text) ? text : ErrorReadable["unknown"];

    /// <summary>工具失败时回给模型的内容(JSON,让模型能读出「发生了什么 + 下一步」)。</summary>
    public static string ErrorPayload(System.Exception ex, string name, string? code = null)
    {
        string key = code ?? ClassifyException(ex);
        return PyJson.Dumps(PyDict.Of(
            "ok", false,
            "error", key,
            "message", ErrorText(key),
            "detail", Py.ExcStr(ex),
            "tool", name));
    }

    /// <summary>
    /// 这个工具调用可能会改到本机的哪些路径（照 Windows 版 Tools.AffectedPaths）。
    /// 检查点（Checkpoint.Snapshot）在写操作之前按这份清单做快照，回退时才知道要还原什么。
    /// 认不出的工具返回空清单 = 不做检查点（只有真的会落盘的写工具才列在这里）。
    /// </summary>
    public static List<string> AffectedPaths(string name, PyDict? args, string instance)
    {
        args ??= new PyDict();
        if (PerfSavesTools.AffectedPaths(name, args, instance) is { } perfSavesPaths)
        {
            return perfSavesPaths; // AI-perf-saves:取舍理由见 PerfSavesTools.AffectedPaths
        }
        // AI-acct-layout-mp:布局写工具的快照路径与实例无关,先于下面的实例解析处理
        if (AcctLayoutMpTools.Handles(name))
        {
            return AcctLayoutMpTools.AffectedPaths(name, args);
        }
        if (ModpackTools.Handles(name))
        {
            return ModpackTools.AffectedPaths(name, args, instance); // AI2-modpack:导出 = 新文件;批量安装 = mods 目录
        }
        if (DeveloperTools.Current?.AffectedPaths(name, args, instance) is { } devPaths)
            return devPaths;
        string instName = Py.S(Py.Or(args.Get("instance"), instance));
        string root;
        try
        {
            root = Instances.GetInstancePath(instName.Length > 0 ? instName : Py.Or(TipCL.Core.Launcher.Instances.EffectiveDefault(), "default"));
        }
        catch (Exception)
        {
            return new List<string>();
        }
        string mods = PPath.Join(root, "mods");
        switch (name)
        {
            case "write_mod_config":
            {
                string rel = Py.LStrip(Py.S(args.Get("path")).Replace("\\", "/"), "/");
                if (rel.Length == 0 || new PPath(rel).Parts.Contains("..") || rel.Contains(":"))
                {
                    return new List<string>();
                }
                return new List<string> { PPath.Join(root, "config", rel) };
            }
            case "delete_mod":
            case "enable_mod":
            case "disable_mod":
            {
                var inst = new Instance(instName.Length > 0 ? instName : Py.Or(Instances.EffectiveDefault(), "default"));
                return Mods.AffectedModPaths(inst, args.Get("version"), args.Get("filename"));
            }
            case "delete_instance":
                return new List<string> { root };
            case "create_instance":
                try
                {
                    return new List<string> { PPath.Join(new PPath(root).Parent.ToString(), Instances.UniqueInstanceName(Py.S(Py.Or(args.Get("name"), "游戏")))) };
                }
                catch (Exception)
                {
                    return new List<string>();
                }
            case "install_mod":
                return new List<string> { mods };
            case "install_shader":
                return new List<string> { PPath.Join(root, "shaderpacks") };
            case "install_resourcepack":
                return new List<string> { PPath.Join(root, "resourcepacks") };
            case "install_datapack":
                return new List<string> { PPath.Join(root, "datapacks") };
            case "install_world":
                return new List<string> { PPath.Join(root, "saves") };
            case "install_modpack":
                return new List<string> { root };
            case "install_game":
                return new List<string> { new Instance(instName.Length > 0 ? instName : null).VersionsDir() };
            // AI-new-features:新写工具的检查点路径(见 NewFeatureEffects.AffectedPaths)
            case "apply_instance_upgrade":
            case "add_server":
            case "remove_server":
            case "export_diagnostic_report":
                return NewFeatureEffects.AffectedPaths(name, args, instance);
            case "download_java":
                try
                {
                    return new List<string> { Config.CONFIG.java_dir };
                }
                catch (Exception)
                {
                    return new List<string>();
                }
            // AI-logs-fs:fs_write 的目标按工具自己的路径守卫解析(与执行、预览是同一份真实路径)
            case "fs_write":
                return AiFsTools.AffectedPaths(args, instance);
            // AI-timemachine:rollback_operations / undo_rollback 不进检查点 —— 时光机自己会整档备份 + 登记撤销会话,
            // 再把整个存档塞进检查点只会撞 512MB 上限。返回默认的空清单。
            default:
                return new List<string>();
        }
    }
}
