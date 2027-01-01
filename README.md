# NX.LiveDebug

[![GitHub](https://img.shields.io/badge/GitHub-dxl1236%2FNX.LiveDebug-blue)](https://github.com/dxl1236/NX.LiveDebug)
[![License](https://img.shields.io/badge/license-MIT-green)](LICENSE.txt)
[![NX](https://img.shields.io/badge/Siemens-NX%2012.0.2-orange)](https://www.plm.automation.siemens.com/)

面向**真实 Siemens NX 进程**的 NX Open 插件开发与自动化回归平台：自动编译、部署、加载、执行、断言验证并记录结构化执行轨迹。外部 Host、CLI 与 Codex 等 MCP 客户端无需附加 Visual Studio，即可完成「改代码 → 编译 → 执行 → 断言 → 撤销」的完整闭环。

> **定位**：本项目是面向真实 NX 进程的**进程内插件开发、自动化回归测试与调试 Agent**，不是通用“NX 建模 MCP”。
>
> **当前状态**：已验证能力、未完成项与文档时效以 [docs/STATUS.md](docs/STATUS.md) 为准。

---

## 核心特性

- **真实进程内主线程执行**：Agent 常驻 `ugraf.exe`，通过 `NxMainThreadDispatcher` 将 NXOpen 调用封送到 NX UI 主线程执行，避免跨线程调用崩溃。
- **零外部依赖 MCP Server**：内置基于 MCP `2025-03-26` 规范的 JSON-RPC 2.0 STDIO 协议栈（`initialize` 回显客户端请求的协议版本），可直接接入 Codex 等客户端，提供 **17 个工具**。
- **源码级即时执行（`run_source`）**：把 C# 源码字符串交给 NX 内 CodeDom 即时编译执行，无需走「编译 DLL → 部署 → 加载」流程，复用主线程调度、前后快照、执行轨迹与日志链路。
- **模型前后快照与断言引擎**：执行前后自动采集 `bodyCount`、`solidBodyCount`、`sheetBodyCount`、`featureCount`、`objectCount`、`partName`、`partFullPath`，支持 `delta` / `eq` / `gt` / `same` 等断言。
- **唯一程序集名迭代**：通过 `LiveDebugBuildIdentity` 条件属性生成唯一程序集名，规避 .NET Framework 同一 AppDomain 内同名程序集不能热替换的限制。
- **版本化部署与无损撤销**：`deploy` / `nx_deploy_plugin` / `nx_iterate_plugin` 将插件复制到新的 `Builds/Build_XXX` 目录（跳过系统运行时 DLL）；写模型测试后可通过 `undo` 回到最近可见撤销标记，不留下残留几何体。
- **完整异常链路与结构化轨迹**：保留反射调用展开后的真实异常类型与堆栈；插件用 `AgentTrace.Emit` 埋点，轨迹随响应返回并落盘到日志文件（带 `rid` 关联 ID），无需断点即可还原中间执行位置与变量值。

---

## 架构概览

```mermaid
flowchart TB
    Client["Codex / CLI 调用方"]
    Host["NX.LiveDebug.Host (net8.0-windows)"]
    Agent["NX.LiveDebug.Agent (net462, ugraf.exe 进程内)"]
    NX["Siemens NX UI 主线程 (NXOpen API)"]

    Client -->|"MCP STDIO (JSON-RPC 2.0) / CLI"| Host
    Host -->|"Named Pipe: NX.LiveDebug.{pid} (JSON 行协议)"| Agent
    Agent -->|"NxMainThreadDispatcher.Invoke"| NX
```

<details>
<summary>查看内部模块职责</summary>

* **NX.LiveDebug.Host**（`net8.0-windows`）
  * `NxInstallFinder` / `NxProcessManager`：探测 NX 安装目录、枚举与启动 `ugraf.exe` 实例。
  * `BuildManager` / `DeployManager`：调用 `dotnet build` 编译插件；`DeployManager` 将输出复制到新的 `Builds/Build_XXX` 版本目录（跳过 `System.*` / `Microsoft.*` / `netstandard` / `mscorlib`）。
  * `AssertionEngine`：离线比对 `beforeSnapshot` 与 `afterSnapshot`。
  * `McpServer` / `ToolCatalog`：零 NuGet 依赖的 MCP STDIO 协议栈与 17 个工具实现。
* **NX.LiveDebug.Agent**（`net462` / C# 6.0）
  * `AgentPipeServer`：后台线程监听 Named Pipe 请求，与 NX 主线程解耦。
  * `NxMainThreadDispatcher`：通过隐藏 WinForms `Control.Invoke` 将请求封送到 NX UI 主线程。
  * `PluginLoader` / `PluginExecutor`：多目录 `AssemblyResolve` 动态加载插件，保留原始异常堆栈并采集前后快照。
  * `SourceCompiler`：CodeDom 即时编译 `run_source` 源码，引用已加载的 NXOpen 与 Contracts，唯一命名并结构化返回编译错误。
  * `ModelInspector`：读取工作部件状态、Body/Feature/Object 计数，执行 `UndoToLastVisibleMark`。
  * `AgentLog` / `AgentCancellation`：结构化日志（`CMD`/`SNAP`/`TRACE`、5MB 轮转）与协作式取消标志。
* **NX.LiveDebug.Contracts**（`net462` + `netstandard2.0`）：两端共享的线协议 DTO，含 `AgentTrace`、`AgentCancellation` 及请求/响应/快照类型。

</details>

---

## 目录结构

```text
NX.LiveDebug
├── config/
│   └── codex.config.toml                 # Codex MCP Server 配置模板（含 cwd 与超时）
├── docs/                                 # 全部专题文档，入口见文末索引
├── scripts/
│   ├── Install-Agent.ps1                 # 部署 Agent 到 Builds/Agent
│   ├── Launch-NX.ps1                     # 启动独立 NX 实例
│   └── Smoke-Test.ps1                    # 一键真机自检（只读 / -WriteTest）
├── tools/
│   ├── legacy/                           # VS 断点调试脚本（可选逃生通道）
│   └── PluginReloadProbe/                # 同名程序集热替换验证探针（实验用）
├── src/
│   ├── NX.LiveDebug.Contracts/           # 线协议 DTO（AgentTrace / AgentCancellation）
│   ├── NX.LiveDebug.Agent/               # NX 进程内常驻 Agent（含 SourceCompiler）
│   ├── NX.LiveDebug.Host/                # 外部 Host CLI 与 MCP STDIO Server
│   ├── NX.LiveDebug.SamplePlugin/        # 示例插件（probe / 建块 / 异常 / 取消）
│   ├── NX.LiveDebug.HolePlugin/          # 实战插件：实体最大面中心打孔
│   └── NX.LiveDebug.FontCurvePlugin/     # 实战插件：最大面文字曲线
├── Builds/                               # 运行时部署目录（仅 .gitkeep 入库，其余忽略）
├── .gitignore
├── LICENSE.txt
├── NX.LiveDebug.sln
└── README.md
```

---

## 快速开始

### 1. 环境要求

| 项 | 要求 |
| --- | --- |
| 操作系统 | Windows（依赖 Named Pipe、Windows 注册表与 WinForms） |
| Siemens NX | NX 12.0.2（已在 `12.0.2.9` 真机验证） |
| .NET | .NET 8 及以上 SDK（目标 `net8.0-windows`）；构建 `net462` 项目需要 .NET Framework 4.6.2 参考程序集（Developer Pack 或 VS 构建工具） |
| Visual Studio | 可选，仅用于 `tools/legacy/` 的断点调试逃生通道 |

> 默认按本机 `E:\Program Files\Siemens\NX 12.0` 配置；如 NX 安装位置不同，请修改
> `src/NX.LiveDebug.Agent`、`src/NX.LiveDebug.SamplePlugin`、`src/NX.LiveDebug.HolePlugin`、
> `src/NX.LiveDebug.FontCurvePlugin` 四个 csproj 中 `NXOpen*.dll` 的 `<HintPath>`。

### 2. 编译并部署 Agent

```powershell
git clone https://github.com/dxl1236/NX.LiveDebug.git
cd NX.LiveDebug

dotnet build NX.LiveDebug.sln
.\scripts\Install-Agent.ps1        # 部署到 Builds\Agent
```

> **构建与加载位置注意**
> - 不要把 `src\...\bin` 下的 DLL 直接加载进 NX：NX 会锁住该文件，导致后续 `dotnet build` 报 MSB3027/MSB3061。
> - 测试请加载 `Builds\` 下的部署副本（`Builds\Agent` 由脚本生成，其他目录由 `nx_iterate_plugin` 或测试副本生成）。
> - 若必须在 NX 已加载状态下重编整个解决方案，使用唯一身份：
>   `dotnet build NX.LiveDebug.sln -p:LiveDebugBuildIdentity=<id>`。
>   不要向整个解决方案传 `-p:AssemblyName`，它会污染 ProjectReference。

### 3. 在 NX 中加载 Agent（每个 NX 实例一次）

外部进程无法直接向运行中的 NX 注入托管程序集，因此默认方式下每个实例首次使用需手动加载一次：

1. 启动 Siemens NX 12.0.2，打开测试部件（或用 `.\scripts\Launch-NX.ps1 -WaitAgent` 启动隔离实例）。
2. 在 NX 界面按 **`Ctrl+U`**，选择 `Builds\Agent\NX.LiveDebug.Agent.dll`。
3. Agent 启动后创建命名管道 `NX.LiveDebug.<NX进程PID>`，日志写入 `%TEMP%\NX.LiveDebug.Agent.log`。

之后在同一 NX 会话中迭代测试任何插件均**无需再按 `Ctrl+U`**。

可选：NX 启动自动加载（`UGII_USER_DIR\startup\` + `Startup()` 入口）的部署方法见
[INSTALLATION.md](docs/INSTALLATION.md#自动加载-agentnx-启动时)；入口与部署样例已就绪，是否已实测以 [STATUS.md](docs/STATUS.md) 为准。

### 4. 验证通信与一键自检

```powershell
# 识别 NX 与进程
dotnet run --project src/NX.LiveDebug.Host -- detect
dotnet run --project src/NX.LiveDebug.Host -- list

# 探针与状态
dotnet run --project src/NX.LiveDebug.Host -- probe <pid>
dotnet run --project src/NX.LiveDebug.Host -- status <pid>
dotnet run --project src/NX.LiveDebug.Host -- part <pid>

# 一键自检（自动发现唯一在线实例，只读不改模型）
.\scripts\Smoke-Test.ps1
.\scripts\Smoke-Test.ps1 -NxPid <pid>     # 多实例时指定
.\scripts\Smoke-Test.ps1 -WriteTest       # 追加 建块 → delta 断言 → undo → 基线核对
```

真机记录（2027-01-01，NX 12.0.2.9）：只读自检 8/8 通过，`-WriteTest` 12/12 通过。

---

## 接入 Codex / MCP

### 1. 配置

将 [config/codex.config.toml](config/codex.config.toml) 合并到 Codex 实际使用的配置文件（默认 `~/.codex/config.toml`；本机为 `E:\Git\.codex\config.toml`，Codex 以 `--mcp-launch-cwd E:\Git\.codex` 启动）。仓库模板已填写本机路径，换机器时按下面的通用形式替换 `<REPO_ROOT>`：

```toml
[mcp_servers.nx_live_debug]
command = "<REPO_ROOT>/src/NX.LiveDebug.Host/bin/Debug/net8.0-windows/NX.LiveDebug.Host.exe"
args = ["--mcp"]
cwd = "<REPO_ROOT>"
enabled = true
startup_timeout_sec = 30
tool_timeout_sec = 120
```

> 使用 Host 自带 `.exe` 而不是裸 `dotnet` + DLL，并显式指定 `cwd`，可避免两个已知问题：
> 依赖 PATH、以及 Codex 以无效工作目录启动子进程（历史报错 `os error 267: 目录名称无效`）。
> 修改配置后需重启 Codex 应用，或在界面把该 MCP 开关关闭再打开，以刷新旧状态缓存。
> 排查记录见 [MCP-SERVER.md](docs/MCP-SERVER.md#启动失败排查记录2026-12-20)。

MCP 服务启动本身不依赖 NX；但多数工具需要 NX 已加载 Agent，否则调用时命名管道等待超时。

### 2. 17 个工具

| 分类 | 工具 |
| --- | --- |
| 环境与进程 | `nx_detect_installations` / `nx_get_status` / `nx_launch_instance` |
| 诊断与恢复 | `nx_probe` / `nx_get_model_state` / `nx_get_part_snapshot` / `nx_undo_last` |
| 日志与异常 | `nx_get_logs` / `nx_get_last_exception` |
| 取消与运行时 | `nx_cancel_plugin` / `nx_runtime_status` |
| 编译与验证 | `nx_build_project` / `nx_deploy_plugin` / `nx_run_plugin` / `nx_verify_plugin` |
| 一站式迭代 | `nx_iterate_plugin`（唯一名构建 → 部署 → 运行 → 断言） |
| 源码即时执行 | `nx_run_source`（源码参数含 `public static string Run(string context)`） |

工具参数与断言格式详见 [MCP-SERVER.md](docs/MCP-SERVER.md)。

### 3. 典型工作流

挂载 Codex 后，可以直接用自然语言驱动完整闭环：

1. **确认基线** → “检查 `nx_live_debug` 运行中的 NX 进程，确认 Agent 在线，读取当前部件的 `bodyCount` 与 `featureCount`。”
2. **修改并断言** → “修改 `SamplePlugin`，编译部署到新 `Builds` 目录，在 NX 中运行并断言 `featureCount` 增量为 1，完成后 `undo`。”
3. **异常定位** → “读取最近异常堆栈和日志尾部，定位原因并修复后重新验证。”
4. **轨迹排查** → “返回 `trace` 和 `get_logs`，指出执行到哪一步出错。”
5. **隔离实例** → “启动一个新的独立 NX 实例。”（在返回的新 PID 窗口 `Ctrl+U` 加载 Agent 后即可隔离测试。）

---

## 实战插件

这两个工程既是实战插件也是真机验收对象：

| 插件 | 能力 | 安全边界 | 验收文档 |
| --- | --- | --- | --- |
| `NX.LiveDebug.HolePlugin` | 仅在实体体的平面面中按包围盒投影面积选最大面；在面内 UV 网格采样求裁剪区内点（避开缺口/内孔），在该点创建简单孔 | 默认 `probe`；打孔需 `mode=punch` 且 `confirm=true`；创建前设撤销标记，失败自动回滚 | [HOLE-PLUGIN-VERIFICATION.md](docs/HOLE-PLUGIN-VERIFICATION.md) |
| `NX.LiveDebug.FontCurvePlugin` | 在最大实体的平面面中选面积最大且含直线边者，在面内生成按边长适配尺寸的文字曲线（支持中英文） | 默认 `probe`；创建需 `mode=create` 且 `confirm=true`；失败回滚 | [FONT-CURVE-VERIFICATION.md](docs/FONT-CURVE-VERIFICATION.md) |

两者的 NX 原生加载入口 `Main` 都会通过 `ListingWindow` 输出探查结果；通过 LiveDebug 执行时走 `Run(jsonContext)`：

```bash
# 只读探查
dotnet run --project src/NX.LiveDebug.Host -- exec <pid> <dll> NX.LiveDebug.HolePlugin.HoleEntry Run '{"mode":"probe"}'

# 带断言执行并撤销
dotnet run --project src/NX.LiveDebug.Host -- verify <pid> <dll> NX.LiveDebug.HolePlugin.HoleEntry Run \
  '{"mode":"punch","confirm":"true"}' \
  '[{"field":"featureCount","op":"delta","expected":1}]'
dotnet run --project src/NX.LiveDebug.Host -- undo <pid>
```

---

## 插件开发指南

### 入口契约

测试插件为 `net462`（C# 6.0 兼容）类库，入口为 `public static string Run(string context)`。`load_and_run` 按指定的 `typeName.methodName` 反射调用（Agent 不自动扫描类型）：

- CLI `exec` / `verify` 与 MCP `nx_run_plugin` / `nx_verify_plugin` 省略入口时默认 `NX.LiveDebug.SamplePlugin.PluginEntry.Run`；
- `nx_iterate_plugin` 要求显式提供 `typeName`；
- `run_source` 省略 `typeName` 时自动扫描含约定入口的类型。

```csharp
namespace MyPlugin
{
    public static class PluginEntry
    {
        public static string Run(string jsonContext)
        {
            // 此处已在 NX UI 主线程，可直接调用 NXOpen API
            return "{\"success\":true}";
        }
    }
}
```

与 `nx_iterate_plugin` 搭配时，插件 csproj 需按条件属性声明程序集名：

```xml
<AssemblyName Condition="'$(LiveDebugBuildIdentity)' == ''">Your.Plugin</AssemblyName>
<AssemblyName Condition="'$(LiveDebugBuildIdentity)' != ''">Your.Plugin.$(LiveDebugBuildIdentity)</AssemblyName>
```

### 源码即时执行（`run_source`）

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
# 第二个参数可以是 .cs 文件路径或内联源码
dotnet run --project src/NX.LiveDebug.Host -- run-source <pid> MyProbe.cs
```

> 源码须兼容 C# 5 语法；每次执行生成唯一程序集名，可在同一会话反复运行。编译失败按行号返回并清空旧轨迹。

### 断言规则

```json
[{"field":"featureCount","op":"delta","expected":1,"description":"建块后特征数 +1"}]
```

| 项 | 支持值 |
| --- | --- |
| 数值 `field` | `bodyCount` / `solidBodyCount` / `sheetBodyCount` / `featureCount` / `objectCount` |
| 字符串 `field` | `partName` / `partFullPath` |
| 数值 `op` | `eq` / `ne` / `gt` / `gte` / `lt` / `lte` / `delta` |
| 字符串 `op` | `eq` / `ne` / `same` |

### 结构化日志与轨迹

```csharp
using NX.LiveDebug.Contracts;

AgentTrace.Emit("phase", "after block created", "featureCount", "9", "bodyCount", "2");
AgentTrace.EmitValue("value", "volume", 6000.0);
```

- **随响应返回**：`run_source` / `nx_run_plugin` / `nx_verify_plugin` 响应中的 `data.trace`（异常路径同样保留）。
- **落盘日志**：`%TEMP%\NX.LiveDebug.Agent.log`，含 `CMD` / `SNAP` / `TRACE` / `ERROR`，均带 `rid` 关联 ID；`logs <pid>` 或 `nx_get_logs` 可取回。
- 详细格式见 [LOGGING-AND-TRACE.md](docs/LOGGING-AND-TRACE.md)。

---

## CLI 与环境变量速查

| CLI 命令 | 说明 |
| --- | --- |
| `detect` / `list` / `launch` | 识别 NX 安装 / 列出运行中 NX 进程 / 启动独立 NX 实例 |
| `ping <pid>` / `probe <pid>` | 纯文本探针 / JSON 探针检查 Agent 在线 |
| `status <pid>` / `part <pid>` / `runtime <pid>` | 会话状态 / 工作部件快照 / 运行时诊断 |
| `logs <pid>` / `exception <pid>` | 日志尾部（最多 200 行）/ 最近一次异常 |
| `undo <pid>` / `cancel <pid>` / `shutdown <pid>` | 撤销到最近可见标记 / 请求协作式取消 / 关闭 Agent 管道 |
| `build <项目或目录> [Debug\|Release]` | 编译插件项目 |
| `deploy <源目录> [Builds 根目录]` | 版本化部署 DLL/PDB 到 `Build_XXX` |
| `exec <pid> <dll> [type] [method] [json]` | 在 NX 主线程执行插件 |
| `run-source <pid> <源码或 .cs> [type] [method] [json]` | 即时编译并执行 C# 源码 |
| `verify <pid> <dll> [type] [method] [json] <assertionsJson>` | 执行并校验前后快照断言（断言通过 0、断言失败 5、执行/通信失败 2） |
| `--mcp` | 启动 MCP STDIO Server |

| 环境变量 | 说明 |
| --- | --- |
| `NXLIVEDEBUG_BUILDS` | 部署相关操作（`deploy`、`nx_deploy_plugin`、`nx_iterate_plugin`）使用的 `Builds` 根目录；未设置时自动向上定位仓库 `Builds` |
| `NXLIVEDEBUG_EXEC_TIMEOUT_MS` | 执行类操作的等待超时毫秒数（CLI `exec`/`verify`/`run-source`，MCP `nx_run_plugin`/`nx_verify_plugin`/`nx_iterate_plugin`/`nx_run_source`），默认 `300000` |

---

## 已知限制

1. **同名程序集不能热替换**：同一 AppDomain 内 `Assembly.LoadFrom` 不会重新加载同名程序集，`PluginLoader` 会明确拒绝同身份程序集。迭代方式：`run_source`（每次唯一名）、`nx_iterate_plugin`（`LiveDebugBuildIdentity` 唯一名）、或重启 NX。
2. **模态对话框阻塞**：NX 弹出模态对话框时会阻塞 UI 主线程，需要主线程调度的命令会等待直到弹窗关闭或 Host 超时。`nx_cancel_plugin` 为**协作式取消**，长任务插件需轮询 `AgentCancellation.IsRequested` 后自行退出，否则只能靠超时兜底。
3. **撤销标记边界**：`undo` 调用 `Session.UndoToLastVisibleMark()`，请在专用测试部件或隔离实例中做写模型测试，避免误撤正在编辑的模型操作。
4. **部署与构建位置**：见前文「构建与加载位置注意」；`Builds/` 下产物被 `.gitignore` 忽略，不入库。
5. **实战插件的几何假设**：打孔插件只在实体体的平面面中按包围盒投影面积选最大面，并用 UV 网格采样找裁剪区内点（避开缺口/内孔，不做钻孔与边界最小距离的精确计算）；文字插件仅考虑最大实体的平面面且要求含直线边。两者均不做面内障碍避让；中文字体依赖单文件 TTF（本机 NX 12 拒绝 `.ttc`，默认 `SimSun-ExtB`）。

---

## 文档索引

| 文档 | 内容 |
| --- | --- |
| [STATUS.md](docs/STATUS.md) | **先看这里**：当前状态、已验证能力、未完成项与文档时效 |
| [ARCHITECTURE.md](docs/ARCHITECTURE.md) | 架构与线程模型 |
| [INSTALLATION.md](docs/INSTALLATION.md) | 安装、首次部署与 Startup 自动加载 |
| [PLUGIN-CONTRACT.md](docs/PLUGIN-CONTRACT.md) | 插件入口与线协议契约 |
| [MCP-SERVER.md](docs/MCP-SERVER.md) | MCP 17 工具、断言参数与 Codex 排障 |
| [LOGGING-AND-TRACE.md](docs/LOGGING-AND-TRACE.md) | 结构化日志与执行轨迹 |
| [DEBUGGING-AND-INSTANCES.md](docs/DEBUGGING-AND-INSTANCES.md) | 调试分层与独立 NX 实例 |
| [LIVE-VERIFICATION.md](docs/LIVE-VERIFICATION.md) | NX 12.0.2 真机验证报告（历史累积记录） |
| [ITERATE-VERIFICATION.md](docs/ITERATE-VERIFICATION.md) | `nx_iterate_plugin` 真机验证 |
| [HOLE-PLUGIN-VERIFICATION.md](docs/HOLE-PLUGIN-VERIFICATION.md) | 最大面中心打孔插件开发与验收 |
| [FONT-CURVE-VERIFICATION.md](docs/FONT-CURVE-VERIFICATION.md) | 最大面文字曲线插件开发与验收 |
| [PHASE1-ACCEPTANCE.md](docs/PHASE1-ACCEPTANCE.md) | 第一阶段验收记录 |
| [TROUBLESHOOTING.md](docs/TROUBLESHOOTING.md) | 常见故障排查 |
