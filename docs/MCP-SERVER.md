# MCP Server（第四阶段）

## 概述

Host 以 `dotnet NX.LiveDebug.Host.dll --mcp` 启动 MCP STDIO Server：
- 协议：MCP 2025-03-26 / JSON-RPC 2.0，换行分帧（每行一条消息）。
- 传输：stdin 收请求，stdout 只发协议帧，日志写 stderr。
- 依赖：零外部 NuGet 包，手写最小协议栈（`McpServer.cs` + `ToolCatalog.cs`）。

## 工具清单（17 个）

| 工具 | 功能 |
|---|---|
| `nx_detect_installations` | 识别本机 NX 安装 |
| `nx_get_status` | 列出 NX 进程与 Agent 管道 |
| `nx_launch_instance` | 启动独立 NX 实例 |
| `nx_probe` | 检查 Agent 在线 |
| `nx_get_model_state` | NX 版本/工作部件/Body/Feature 计数 |
| `nx_get_part_snapshot` | 当前部件模型快照 |
| `nx_get_logs` | Agent 日志；可传 `requestId` 精确筛选单次请求 |
| `nx_get_last_exception` | 最近异常 |
| `nx_undo_last` | 撤销到最近可见标记（测试后恢复模型） |
| `nx_cancel_plugin` | 请求协作式取消（长任务插件需轮询取消标志） |
| `nx_runtime_status` | 运行时诊断：活跃连接数与取消标志 |
| `nx_build_project` | 编译插件项目 |
| `nx_deploy_plugin` | 版本化部署 DLL/PDB |
| `nx_run_plugin` | 加载并反射运行插件 |
| `nx_verify_plugin` | 运行插件 + 前后快照断言 |
| `nx_run_source` | 在 NX 内即时编译 C# 源码并执行，无需部署 DLL |
| `nx_iterate_plugin` | 唯一程序集名构建、版本化部署、运行并返回前后快照；支持可选快照断言 |

`nx_run_source` 的 `code` 参数为 C# 源码字符串，须含 `public static string Run(string context)`；可选 `typeName`/`methodName`/`context`。源码可 `using NXOpen` 与 `using NX.LiveDebug.Contracts`（后者可用 `AgentTrace.Emit` 埋点）。编译错误按行号结构化返回。前提已由 nx-ai-bridge selfcheck 在 NX 12.0.2.9 真机验证，详见 LIVE-VERIFICATION.md 第十一节。

### 按需几何探查

遇到快照未覆盖的几何问题时，优先让模型用 `nx_run_source` 编写只读 C# 查询，而不是先扩展固定快照结构。查询应返回紧凑 JSON，并包含稳定关联字段（body/face 顺序索引、面类型、面积、质心/法向等任务必需值）。例如“最大面中心打孔”先查询候选最大面和中心，再用独立建模调用操作；这样能在修改前检查选面与孔位。

复杂测量需按 NX 12 实际 API 编写并先运行只读查询确认。不要假设当前基础快照包含面积、质心或法向。

`nx_verify_plugin` 的 `assertions` 参数为 JSON 数组字符串，规则字段：
- `field`：`bodyCount` / `featureCount` / `partName` / `partFullPath` / `solidBodyCount` / `sheetBodyCount` / `objectCount`
- `op`：`eq` / `ne` / `gt` / `gte` / `lt` / `lte` / `delta`（delta = after-before）/ `same`（字符串前后相同）
- `expected`（数值）/ `expectedString`（字符串）/ `description`

示例：
```json
[{"field":"featureCount","op":"delta","expected":1,"description":"建块后特征+1"}]
```

`nx_iterate_plugin` 接受相同格式的可选 `assertions` 字符串；一次调用完成构建、部署、执行和快照断言。`nx_get_logs` 可提供 `requestId`，只返回该请求关联的日志行。

唯一名前提：`nx_iterate_plugin` 与 `nx_build_project(uniqueAssemblyIdentity=true)` 依赖插件 csproj 用条件属性声明 AssemblyName（消费 Host 传入的 `LiveDebugBuildIdentity`），示例：

```xml
<AssemblyName Condition="'$(LiveDebugBuildIdentity)' == ''">Your.Plugin</AssemblyName>
<AssemblyName Condition="'$(LiveDebugBuildIdentity)' != ''">Your.Plugin.$(LiveDebugBuildIdentity)</AssemblyName>
```

2026-12-18 真机验证：早期实现用 `-p:AssemblyName` 全局属性，导致 `Ambiguous project name` 构建失败；改为条件属性后 build→deploy 段通过（唯一名 DLL 正确生成并部署到 `Build_XXX`）。run 段需 NX 进程已加载 Agent（Ctrl+U），否则 Named Pipe 连接超时。

## 接入 Codex

见 `config/codex.config.toml`，合并到 `~/.codex/config.toml` 后重启 MCP 服务。

本机实际配置目录为 `E:\Git\.codex\config.toml`（由 Codex 进程参数 `--mcp-launch-cwd E:\Git\.codex` 决定，不一定是 `C:\Users\Sloan\.codex`）。

### 启动失败排查记录（2026-12-20）

- 现象：Codex 界面显示「nx_live_debug 启动失败，耗时 3.8 秒 · 17 个工具」。
- 历史根因：Codex 日志 `logs_2.sqlite` 中记录 `MCP server startup failed server_name="nx_live_debug" error=目录名称无效。(os error 267)`。这是 **启动工作目录无效**，不是 Host 或 NX 的问题——当时用裸 `dotnet` + DLL 参数，Codex 未能解析出有效 cwd。
- 实测：手动以 stdin 发送 `initialize` / `tools/list` 给 Host，均能正常返回 17 个工具；Codex 服务列表日志也出现 `server_name=nx_live_debug: Service started ... server_info name="nx-live-debug"`，说明后端已可启动，界面文案是旧状态缓存。
- 修复配置：改用 Host 自带 `NX.LiveDebug.Host.exe` 作为 `command`，`args=["--mcp"]`，并显式写 `cwd` 与 `startup_timeout_sec=30` / `tool_timeout_sec=120`。修改后重启 Codex 或把 MCP 开关关闭再打开即可刷新状态。
- 注意：MCP 服务本身启动不依赖 NX；但 17 个工具中大部分需要 NX 进程已 Ctrl+U 加载 Agent，否则调用时 Named Pipe 超时。

## 验证结果

### 最新全量回归（2026-12-19，NX 12.0.2.9 真机，PID 6116）

| 项 | 结论 | 证据 |
|---|---|---|
| initialize 帧 | ✅ | 回显 protocolVersion=2025-03-26，capabilities.tools，serverInfo |
| tools/list | ✅ | **17 个工具**全部列出，inputSchema 全部 JSON 合法 |
| tools/call nx_probe | ✅ | isError=false、success=true、"Agent online." |
| tools/call nx_get_model_state | ✅ | 真机返回 nxVersion=12.0.2.9、workPart=ASSA、bodyCount=1、featureCount=16 |
| tools/call nx_runtime_status | ✅ | 返回 activeClients 与 cancellationRequested 标志 |
| tools/call nx_run_source | ✅ | 源码编译执行成功（returnValue 正确、`trace` 含埋点），无 CS0012 |
| tools/call nx_verify_plugin | ✅ | assertion.passed=true |
| tools/call nx_iterate_plugin | ✅ | 唯一名构建 → 部署 → 运行 → 断言全链路通过 |
| 异常处理 | ✅ | schema 非法曾导致崩溃，已修：HandleLine 加 try/catch 返回 -32603，不终止 stdio 循环 |

详见 [LIVE-VERIFICATION.md](LIVE-VERIFICATION.md) 第十一节与 [ITERATE-VERIFICATION.md](ITERATE-VERIFICATION.md)。

### 历史记录（2026-12-13，工具数 13）

该轮验证 13 个工具全部列出且 inputSchema 合法，`nx_get_model_state` 返回 workPart=ASSA_dwg、`nx_verify_plugin` 断言通过；工具数历经 13→15→16→17 演进，当前以 17 为准。

## 本阶段发现并修复的 Bug

1. `nx_verify_plugin` 的 inputSchema 手工拼字符串时少了一层大括号，`nx_run_plugin`/`nx_verify_plugin` 的 schema 非法 JSON，导致 tools/list 崩溃。已补齐 `"{" + props + "}"` 并加全量 schema 校验（当时 13/13 合法）。
2. 工具返回序列化为 PascalCase，与 CLI 输出不一致。已统一为 camelCase。
3. HandleLine 无异常保护，单个工具定义错误会终止整个 MCP 循环。已加保护，内部异常按 JSON-RPC -32603 返回。

## 断言引擎（第三阶段，MCP 复用）

断言引擎 `AssertionEngine.cs` 位于 Host 侧，纯数据比较、不触及 NX API：
- 离线单测 8/8 通过（空规则、delta 通过/失败、gte、partName same/eq、混合规则、null 快照）。
- 真机双向验证：probe 场景断言 delta=1 → 正确判失败（退出码 5）；断言 delta=0 + partName same → 正确判通过（退出码 0）。

命令行等价入口：`verify <pid> <dll> [type] [method] [context] <assertionsJson>`。
