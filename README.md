# NX.LiveDebug

[![GitHub](https://img.shields.io/badge/GitHub-dxl1236%2FNX.LiveDebug-blue)](https://github.com/dxl1236/NX.LiveDebug)
[![License](https://img.shields.io/badge/license-MIT-green)](LICENSE.txt)
[![NX](https://img.shields.io/badge/Siemens-NX%2012.0.2-orange)](https://www.plm.automation.siemens.com/)

让 **Codex / AI Coding Agent / 外部 Host** 在**真实 Siemens NX 进程内**自动编译、部署、加载、执行、断言验证与结构化日志追踪 NX Open 插件的开发调试平台。

> **核心定位**：不是“NX 建模 MCP”，而是面向真实 NX 进程的**进程内插件开发、自动化回归测试与调试 Agent**。
>
> **当前状态索引**：已验证能力、遗留限制与文档时效以 [docs/STATUS.md](docs/STATUS.md) 为准。

## 核心特性

- **真实进程内主线程执行**：Agent 常驻于 `ugraf.exe` 进程内，通过 `NxMainThreadDispatcher` 将所有 NXOpen API 调用调度至 NX UI 主线程（`ThreadId=1`）执行，避免跨线程调用导致崩溃。

- **零外部依赖 MCP Server**：内置符合 MCP `2025-03-26`（JSON-RPC 2.0 STDIO）规范的服务器，开箱接入 Codex 等 AI 编程客户端，提供 17 个即用工具。

- **源码级即时执行（`run_source`）**：无需编译部署 DLL，直接把 C# 源码字符串交给 NX 进程内 CodeDom 即时编译并执行（`nx_run_source` / `run-source`）。复用与插件相同的主线程调度、前后快照、执行轨迹与日志链路。编译失败按行号结构化返回。

- **模型前后快照与断言引擎**：插件执行前后自动捕获 `ModelSnapshot`（`bodyCount`、`solidBodyCount`、`sheetBodyCount`、`featureCount`、`objectCount`、`partName` 等），支持 `delta` / `eq` / `gt` / `same` 等自动化断言。

- **版本化隔离部署**：每次构建自动部署到独立的 `Builds/Build_XXX` 目录并跳过系统运行时 DLL，规避 .NET Framework 同名程序集加载冲突。

- **无损撤销工作流**：支持在建模测试前设置可见撤销标记，验证后一键 `undo` 恢复测试部件，不留下残留几何体。

- **完整异常链路与结构化执行轨迹**：保留反射调用展开后的真实异常类型与堆栈；插件可通过 `AgentTrace.Emit` 主动埋点，执行轨迹随响应返回并同步落盘，宿主仅凭日志即可还原中间执行位置与变量值（无需 VS 断点）。

## 架构概览

```
flowchart TB
    Client["Codex / CLI 调用方"]
    Host["NX.LiveDebug.Host (net8.0-windows)"]
    Agent["NX.LiveDebug.Agent (net462, ugraf.exe 进程内)"]
    NX["Siemens NX UI 主线程 (NXOpen API)"]

    Client -->|"MCP STDIO (JSON-RPC 2.0) / CLI"| Host
    Host -->|"Named Pipe: NX.LiveDebug.&lt;pid&gt; (JSON 线协议)"| Agent
    Agent -->|"NxMainThreadDispatcher.Invoke"| NX

```

<details>
<summary>查看内部模块职责拆解</summary>

* **NX.LiveDebug.Host**（`net8.0-windows`）

  * `NxInstallFinder` / `NxProcessManager`：多注册表与环境变量探测 NX 安装目录、枚举/启动 `ugraf.exe` 实例。

  * `BuildManager` / `DeployManager`：调用 `dotnet build` 编译插件并版本化部署到 `Builds/Build_XXX`。

  * `AssertionEngine`：纯离线比对 `beforeSnapshot` 与 `afterSnapshot`。

  * `McpServer` / `ToolCatalog`：零 NuGet 依赖的 MCP STDIO 协议栈与 17 个工具实现。

* **NX.LiveDebug.Agent**（`net462` / C# 6.0）

  * `AgentPipeServer`：后台线程监听 Named Pipe 请求，与主线程解耦。

  * `NxMainThreadDispatcher`：基于隐藏 WinForms `Control.Invoke` 将请求封送至 NX UI 主线程。

  * `PluginLoader` / `PluginExecutor`：动态多目录 `AssemblyResolve` 加载插件、保留原始异常堆栈并捕获前后快照。

  * `SourceCompiler`：用 CodeDom 在 NX 进程内即时编译 `run_source` 提交的 C# 源码（引用已加载的 NXOpen 与 Contracts），唯一命名程序集规避同名冲突，结构化返回编译错误。

  * `ModelInspector`：读取工作部件状态、Body/Feature/Object 计数及执行 `UndoToLastVisibleMark`。

  * `AgentLog` / `AgentCancellation`：结构化日志（`CMD`/`SNAP`/`TRACE`、`rid` 关联 ID、5MB 轮转）与协作式取消标志。

* **NX.LiveDebug.Contracts**（`net462` + `netstandard2.0`）：两端共享的 JSON 线协议 DTO，含 `AgentTrace`（源码/插件埋点）、`AgentCancellation`（取消标志）及各请求/响应/快照类型。

</details>

## 目录结构

```
NX.LiveDebug
├── config/
│   └── codex.config.toml           # Codex MCP Server 配置模板
├── docs/                           # 架构、安装、契约、MCP、日志与实机验证文档
│   ├── STATUS.md                   # 当前项目状态与验证索引（先看这里）
│   ├── ARCHITECTURE.md             # 架构设计
│   ├── INSTALLATION.md             # 安装与首次部署
│   ├── PLUGIN-CONTRACT.md          # 插件入口与协议契约
│   ├── MCP-SERVER.md               # MCP Server 说明（17 个工具）
│   ├── LOGGING-AND-TRACE.md        # 结构化日志与执行轨迹
│   ├── DEBUGGING-AND-INSTANCES.md  # 调试与多实例隔离
│   ├── LIVE-VERIFICATION.md        # NX 12.0.2 真机验证报告
│   ├── ITERATE-VERIFICATION.md     # nx_iterate_plugin 真机验证报告
│   ├── HOLE-PLUGIN-VERIFICATION.md # 最大面中心打孔插件开发与真机验收
│   ├── FONT-CURVE-VERIFICATION.md  # 最大面文字曲线插件开发与真机验收
│   ├── PHASE1-ACCEPTANCE.md        # 第一阶段验收记录
│   └── TROUBLESHOOTING.md          # 常见故障排查
├── scripts/
│   ├── Install-Agent.ps1           # 部署 Agent 到 Builds/Agent
│   ├── Launch-NX.ps1               # 启动独立 NX 实例并等待 Agent 上线
│   └── Smoke-Test.ps1              # 一键真机自检（只读；-WriteTest 做创建+断言+undo）
├── tools/
│   ├── legacy/                     # 可选逃生通道：VS 断点调试脚本（非核心流程）
│   │   ├── Attach-VS.ps1           # 辅助 Visual Studio 附加到 ugraf.exe
│   │   └── Set-VSBreakpoint.ps1    # 辅助设置断点
│   └── PluginReloadProbe/          # 同名程序集热替换验证探针（实验用）
├── src/
│   ├── NX.LiveDebug.Contracts/     # JSON 线协议 DTO（含 AgentTrace / AgentCancellation）
│   ├── NX.LiveDebug.Agent/         # NX 进程内常驻 Agent（含 SourceCompiler）
│   ├── NX.LiveDebug.Host/          # 外部 Host CLI 与 MCP STDIO Server
│   ├── NX.LiveDebug.SamplePlugin/  # 示例测试插件（含探针/建块/异常/取消演示）
│   ├── NX.LiveDebug.HolePlugin/    # 实战插件：实体最大面中心打孔（probe/punch + undo 保护）
│   └── NX.LiveDebug.FontCurvePlugin/ # 实战插件：最大面文字曲线（probe/create + 可见反馈）
├── Builds/                         # 运行时部署目录（仅 .gitkeep 入库，其余被 .gitignore 忽略）
├── .gitignore
├── LICENSE.txt
├── NX.LiveDebug.sln
└── README.md

```

## 环境要求

* **操作系统**：Windows（依赖 Named Pipe、Windows 注册表与 Windows Forms）。

* **Siemens NX**：NX 12.0.2（已在 `12.0.2.9` 真机验证）。

  > 如果你的 NX 安装路径不是 `E:\Program Files\Siemens\NX 12.0`，请在编译前修改 `src/NX.LiveDebug.Agent/NX.LiveDebug.Agent.csproj` 与 `src/NX.LiveDebug.SamplePlugin/NX.LiveDebug.SamplePlugin.csproj` 中 `NXOpen*.dll` 的 `<HintPath>`。

* **.NET SDK**：支持构建 `net462` 与 `net8.0-windows` 的 .NET 8 / .NET 9 SDK。

* **Visual Studio**（可选，非核心流程）：仅用于遗留的断点调试逃生通道，脚本位于 `tools/legacy/`；日常开发只需结构化日志与执行轨迹。

## 快速开始

### 1. 克隆并编译解决方案

```
git clone https://github.com/dxl1236/NX.LiveDebug.git
cd NX.LiveDebug

# 编译整个解决方案
dotnet build NX.LiveDebug.sln

# 将 Agent 及 Contracts 依赖部署到 Builds/Agent
.\scripts\Install-Agent.ps1

```

> **构建与加载位置注意**：不要直接把 `src\...\bin` 下的默认名 DLL 加载进 NX——NX 会锁住该文件，导致后续 `dotnet build` 报 MSB3027/MSB3061。测试请一律加载 `Builds\` 下的部署副本（由 `Install-Agent.ps1` 或 `nx_iterate_plugin` 生成）。若必须在 NX 已加载状态下重编整个解决方案，使用唯一身份：`dotnet build NX.LiveDebug.sln -p:LiveDebugBuildIdentity=<id>`（不要把 `-p:AssemblyName` 传给整个解决方案）。

### 2. 在 NX 中加载 Agent（每个 NX 实例仅需一次）

由于外部进程无法直接向运行中的 NX 注入托管程序集，每个 NX 实例首次使用时需手动加载一次 Agent：

1. 启动 Siemens NX 12.0.2 并打开一个测试部件（或运行 `.\scripts\Launch-NX.ps1 -WaitAgent` 启动隔离实例）。

2. 在 NX 界面按 **`Ctrl+U`**，选择 `Builds\Agent\NX.LiveDebug.Agent.dll`（部署副本，不要选 `src\...\bin` 下的文件）。

3. Agent 启动后会创建管道 `NX.LiveDebug.<NX进程PID>`，日志写入 `%TEMP%\NX.LiveDebug.Agent.log`。

> 之后迭代测试任何插件均**无需再按 `Ctrl+U`**，由 Agent 在进程内自动加载执行。
>
> 可选：NX 启动自动加载（`startup` 目录 + `Startup()` 入口）的部署方式见 [INSTALLATION.md](docs/INSTALLATION.md#自动加载-agentnx-启动时)；该方式入口与部署包已就绪，本机真机实测状态见 [STATUS.md](docs/STATUS.md)。

### 3. 验证通信闭环

```
# 识别本机 NX 安装与运行中的进程（获取 PID）
dotnet run --project src/NX.LiveDebug.Host -- detect
dotnet run --project src/NX.LiveDebug.Host -- list

# 探针与状态检查
dotnet run --project src/NX.LiveDebug.Host -- ping <pid>
dotnet run --project src/NX.LiveDebug.Host -- probe <pid>
dotnet run --project src/NX.LiveDebug.Host -- status <pid>
dotnet run --project src/NX.LiveDebug.Host -- part <pid>

```

### 4. 一键真机自检

NX 中已加载 Agent 后，直接运行（自动发现唯一在线实例，只读不改模型）：

```powershell
.\scripts\Smoke-Test.ps1                  # probe/runtime/part/run-source/日志/快照不变，全自动
.\scripts\Smoke-Test.ps1 -NxPid 14080     # 多实例时指定 PID
.\scripts\Smoke-Test.ps1 -WriteTest       # 额外做建模写测试：建块 -> delta 断言 -> undo -> 基线核对
```

---

## 在 Codex / MCP 中使用

### 1. 接入 Codex MCP Server

将以下配置合并到 `~/.codex/config.toml`（Windows 路径请使用正斜杠 `/`，并将 `<REPO_ROOT>` 替换为你的本地仓库路径）：

```
[mcp_servers.nx_live_debug]
command = "dotnet"
args = [
    "<REPO_ROOT>/src/NX.LiveDebug.Host/bin/Debug/net8.0-windows/NX.LiveDebug.Host.dll",
    "--mcp"
]
# 可选：Host 默认会自动向上定位仓库下的 Builds 目录；如需显式指定，建议使用内联表以免影响后续 TOML 键作用域
# env = { NXLIVEDEBUG_BUILDS = "<REPO_ROOT>/Builds" }

```

重启 Codex MCP 服务后，即可使用全部 **17 个 MCP 工具**：

| 分类 | 工具名 | 说明 |
| ----- | ----- | ----- | 
| 环境与进程 | `nx_detect_installations` / `nx_get_status` / `nx_launch_instance` | 探测 NX 安装 / 列出运行中进程 / 启动隔离实例 |
| 诊断与恢复 | `nx_probe` / `nx_get_model_state` / `nx_get_part_snapshot` | 检查在线状态 / 读取 NX 状态 / 获取模型快照 |
| 日志与异常 | `nx_get_logs` / `nx_get_last_exception` / `nx_undo_last` | 读取 Agent 日志 / 最近异常堆栈 / 撤销测试改动 |
| 编译与验证 | `nx_build_project` / `nx_deploy_plugin` / `nx_run_plugin` / `nx_verify_plugin` | 编译项目 / 版本化部署 / 运行插件 / 运行并断言 |
| 一站式迭代 | `nx_iterate_plugin` | 唯一名构建 → 版本化部署 → 运行 → 可选快照断言（插件 csproj 需支持 `LiveDebugBuildIdentity`） |
| 源码即时执行 | `nx_run_source` | 在 NX 内即时编译 C# 源码并执行，无需部署 DLL |
| 取消与诊断 | `nx_cancel_plugin` / `nx_runtime_status` | 请求协作式取消 / 查看活跃连接与取消标志 |

### 2. 加载到 Codex 后的实战工作流

挂载成功后，无需再手动输入 CLI 命令，直接通过自然语言指挥 Codex 完成「**改代码 → 编译 → 部署 → 在真实 NX 内运行 → 断言验证 → 查错修复 → 撤销清理**」闭环：

1. **确认环境与基线状态**（先在 NX 中按 `Ctrl+U` 加载一次 Agent）：

   > “用 `nx_live_debug` 检查当前运行中的 NX 进程，确认 Agent 是否在线，并读取当前工作部件的 `bodyCount` 和 `featureCount`。”

2. **修改插件并自动断言验证**：

   > “帮我在 `src/NX.LiveDebug.SamplePlugin` 中修改/新增功能，编译并部署到 `Builds` 新目录，在当前 NX 实例上运行并断言 `featureCount` 增量等于 1，验证完成后执行 `undo` 恢复模型。”

3. **异常排查闭环**：

   > “刚才运行失败了，帮我查一下 Agent 的最近异常堆栈和日志尾部，定位原因并修复后重新编译验证。”

4. **查看执行轨迹定位问题**（无需 VS 断点）：

   > “运行刚才的插件，把返回的 `trace` 和 `get_logs` 一起给我，帮我定位是哪一步出错。”

   Agent 会在插件执行时自动采集 `AgentTrace.Emit` 埋点（入口参数、关键变量、快照摘要），
   随 `nx_run_plugin` / `nx_verify_plugin` 响应返回，并同步写入 `%TEMP%\NX.LiveDebug.Agent.log`。
   AI 通过 `nx_get_logs` 即可取回带 `rid` 关联 ID 的结构化日志，还原完整执行路径。

5. **启动独立隔离 NX 实例**：

   > “帮我启动一个新的独立 NX 实例。”（Codex 调用 `nx_launch_instance` 返回新 PID，你在新窗口 `Ctrl+U` 加载 Agent 后即可隔离测试）。

---

## 插件开发与 CLI 进阶使用

### 1. 插件入口约定

测试插件需为 `net462`（C# 6.0 兼容）类库，暴露如下静态方法（Agent 不做自动扫描，由调用方显式指定类名与方法名）：

```
namespace MyPlugin
{
    public static class PluginEntry
    {
        public static string Run(string jsonContext)
        {
            // 此处已运行在 NX UI 主线程，可直接调用 NXOpen API
            return "{\"success\":true}";
        }
    }
}

```

### 2. 源码级即时执行（无需部署 DLL）

不想为一次试验走完整「改代码 → 编译 → 部署」流程时，可用 `nx_run_source`（MCP）或 `run-source`（CLI）直接把 C# 源码交给 NX 进程即时编译执行。源码需提供约定入口 `public static string Run(string context)`，可 `using NXOpen` 直接调用 NX API，也可 `using NX.LiveDebug.Contracts` 用 `AgentTrace.Emit` 埋点：

```csharp
using NXOpen;
using NX.LiveDebug.Contracts;

public class Probe
{
    public static string Run(string context)
    {
        Session session = Session.GetSession();
        AgentTrace.Emit("probe", "work part",
            "name", session.Parts.Work == null ? "<null>" : session.Parts.Work.Leaf);
        return "{\"success\":true}";
    }
}
```

```bash
# CLI：第二个参数可以是源码文件路径，也可以是内联源码字符串
dotnet run --project src/NX.LiveDebug.Host -- run-source <pid> MyProbe.cs
```

> 前提已在 NX 12.0.2.9 真机验证（CodeDom 可用、NXOpen 引用可抓取）。源码须用 C# 5 语法；每次执行生成唯一程序集名，可在同一会话反复运行。注意：这以用户权限执行任意代码，仅用于受控测试。

### 3. 编译、部署、运行与断言（CLI）

```
# 编译与版本化部署
dotnet run --project src/NX.LiveDebug.Host -- build src/NX.LiveDebug.SamplePlugin
dotnet run --project src/NX.LiveDebug.Host -- deploy src/NX.LiveDebug.SamplePlugin/bin/Debug/net462

# 运行只读探针（不修改模型）
dotnet run --project src/NX.LiveDebug.Host -- exec <pid> Builds/Build_001/NX.LiveDebug.SamplePlugin.dll NX.LiveDebug.SamplePlugin.PluginEntry Run "{\"mode\":\"probe\"}"

# 建块并应用前后快照断言（通过返回退出码 0，失败返回 5）
dotnet run --project src/NX.LiveDebug.Host -- verify <pid> Builds/Build_001/NX.LiveDebug.SamplePlugin.dll `
  NX.LiveDebug.SamplePlugin.PluginEntry Run `
  '{"mode":"create_block","confirm":"true"}' `
  '[{"field":"featureCount","op":"delta","expected":1,"description":"建块后特征数加1"}]'

# 撤销测试改动
dotnet run --project src/NX.LiveDebug.Host -- undo <pid>

```

**支持的断言规则字段**：

| 类别 | 支持值 | 说明 |
| ----- | ----- | ----- | 
| 数值字段 (`field`) | `bodyCount` / `solidBodyCount` / `sheetBodyCount` / `featureCount` / `objectCount` | 配合 `expected`（整数）比较 |
| 字符串字段 (`field`) | `partName` / `partFullPath` | 配合 `expectedString`（字符串）比较 |
| 数值操作符 (`op`) | `eq` / `ne` / `gt` / `gte` / `lt` / `lte` / `delta` | `delta` 表示 `after - before == expected` |
| 字符串操作符 (`op`) | `eq` / `ne` / `same` | `same` 表示执行前后字符串值不变 |

### 4. 结构化日志与执行轨迹（主线）

插件在开发时主动埋点，即可在不附加调试器的情况下还原中间执行位置与变量值：

```csharp
using NX.LiveDebug.Contracts;

AgentTrace.Emit("phase", "after block created",
    "featureCount", "9", "bodyCount", "2");
AgentTrace.EmitValue("value", "volume", 6000.0);
```

执行后轨迹有两条获取路径：

1. **随响应返回**：`nx_run_plugin` / `nx_verify_plugin` 的 `data.trace`（异常路径同样带回）；
2. **落盘日志**：`%TEMP%\NX.LiveDebug.Agent.log`，含 `CMD` 命令开始/结束、耗时、`SNAP` 快照摘要、`TRACE` 事件、`ERROR` 异常，均带 `rid` 关联 ID。

```bash
dotnet run --project src/NX.LiveDebug.Host -- logs <pid>     # 取回日志尾部
```

> 可选的 VS 断点调试已降级为逃生通道，脚本位于 `tools/legacy/`，仅在需要单步/改值等极端场景使用，日常闭环不依赖它。

---

## 命令行与环境变量速查

| CLI 命令 | 说明 |
| ----- | ----- | 
| `detect` / `list` / `launch` | 识别 NX 安装 / 列出运行中 NX 进程 / 启动独立 NX 实例 |
| `ping <pid>` / `probe <pid>` | 纯文本探针 / JSON 探针检查 Agent 在线 |
| `status <pid>` / `part <pid>` | 获取 NX 会话状态 / 当前工作部件完整快照 |
| `logs <pid>` / `exception <pid>` | 读取 Agent 日志尾部（最多 200 行）/ 最近一次异常 |
| `undo <pid>` / `shutdown <pid>` | 撤销到最近可见标记 / 关闭 Agent Named Pipe 服务 |
| `build <项目或目录> [Debug\|Release]` | 编译插件项目 | 
| `deploy <源目录> [Builds根目录]` | 版本化部署 DLL/PDB 到 `Build_XXX` |
| `exec <pid> <dll> [type] [method] [json]` | 在 NX UI 主线程执行插件 |
| `run-source <pid> <源码或.cs文件> [type] [method] [json]` | 在 NX 内即时编译 C# 源码并执行（无需部署 DLL） |
| `verify <pid> <dll> [type] [method] [json] <assertionsJson>` | 执行插件并校验前后快照断言 |
| `--mcp` | 启动 MCP STDIO Server |

**环境变量**：

* `NXLIVEDEBUG_BUILDS`：自定义 `deploy` 与 `nx_deploy_plugin` 的 `Builds` 根目录（未设置时自动向上定位仓库 `Builds` 目录）。

* `NXLIVEDEBUG_EXEC_TIMEOUT_MS`：`exec` / `verify` 等待 Agent 响应的超时毫秒数（默认 `300000` ms，即 5 分钟）。

## 已知限制与注意事项

1. **同名程序集不能热替换**：.NET Framework 的 `Assembly.LoadFrom` 对同一 `AppDomain` 内已加载过的同名程序集不会重新加载新版本，`PluginLoader` 会明确拒绝同身份程序集（防止静默执行旧代码）。同一会话内迭代有三种方式：① 用 `nx_run_source`（CodeDom 每次唯一名，无需部署）；② 用 `nx_iterate_plugin`（插件 csproj 按条件属性消费 `LiveDebugBuildIdentity` 生成唯一名，见 `docs/MCP-SERVER.md`）；③ 重启 NX 后重新 `Ctrl+U`。注意唯一名不能用 `-p:AssemblyName` 全局属性，否则会污染 ProjectReference 导致构建失败。

2. **模态对话框阻塞 / 取消机制**：当 NX 弹出模态对话框阻塞 UI 主线程时，需要主线程调度的命令会等待直到弹窗关闭或触发 Host 超时（默认 5 分钟，`NXLIVEDEBUG_EXEC_TIMEOUT_MS` 可调）。由于 NXOpen 调用必须在主线程同步执行，无法安全强杀运行中的插件；`nx_cancel_plugin` 采用**协作式取消**——设置进程内标志，长耗时插件需在循环中轮询 `AgentCancellation.IsRequested`（或 `ThrowIfRequested()`）自行安全退出；不配合的插件只能靠 Host 超时兜底。Agent 管道已支持并发连接，cancel 命令可与运行中的 exec 并发送达。

3. **撤销标记边界**：`undo` 调用 `Session.UndoToLastVisibleMark()`，请在专用测试部件或隔离实例中执行写模型测试，避免误撤正在编辑的模型操作。

4. **构建/加载位置**：把 `src\...\bin` 下的 DLL 直接加载进 NX 会锁文件，导致默认 `dotnet build` 被 MSB3027 拦住；请加载 `Builds\` 副本，或用 `-p:LiveDebugBuildIdentity=<id>` 以唯一程序集名构建整个解决方案。

## 更多文档

* [当前项目状态与验证索引](docs/STATUS.md)

* [架构设计](docs/ARCHITECTURE.md)

* [安装与首次部署](docs/INSTALLATION.md)

* [插件入口与协议契约](docs/PLUGIN-CONTRACT.md)

* [MCP Server 说明](docs/MCP-SERVER.md)

* [结构化日志与执行轨迹](docs/LOGGING-AND-TRACE.md)

* [调试与多实例隔离（VS 调试为逃生通道）](docs/DEBUGGING-AND-INSTANCES.md)

* [NX 12.0.2 真机验证报告](docs/LIVE-VERIFICATION.md)

* [`nx_iterate_plugin` 真机验证报告](docs/ITERATE-VERIFICATION.md)

* [最大面中心打孔插件开发与真机验收](docs/HOLE-PLUGIN-VERIFICATION.md)

* [最大面文字曲线插件开发与真机验收](docs/FONT-CURVE-VERIFICATION.md)

* [第一阶段验收记录](docs/PHASE1-ACCEPTANCE.md)

* [常见故障排查](docs/TROUBLESHOOTING.md)