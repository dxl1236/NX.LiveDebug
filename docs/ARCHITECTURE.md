# 架构说明

## 三大部分

```
Codex / 人工
    |  CLI（第四阶段改为 MCP）
NX.LiveDebug.Host  (net8.0-windows)
    |  Named Pipe 客户端 + JSON
    |  环境识别 / 进程管理 / 编译部署（后两项目前部分实现）
    v  Named Pipe: NX.LiveDebug.<pid>
真实 NX 12.0.2 进程
    |
NX.LiveDebug.Agent  (net462, C#6.0, 常驻)
    |  Pipe 接收线程 -> JSON 解析 -> NX UI 主线程调度 -> NX API
    v
NXOpen API / 测试插件
```

## 关键设计决策

### 线程安全（最重要）
Named Pipe 接收线程**绝不**直接调用 NX API。所有触及 NX 的命令由 `NxCommandHandler` 经 `NxMainThreadDispatcher.Invoke<T>` 同步投递到 NX UI 主线程。调度基于 WinForms `Control.Invoke`/`BeginInvoke`，已在 NX 12.0.2 真机验证可靠。

### 通信协议
- 传输：Windows Named Pipe，字节流，一行一条 JSON。
- 管道名：`NX.LiveDebug.<pid>`（按 PID 隔离，支持多 NX 实例）。
- 序列化：Agent 用 `DataContractJsonSerializer`，Host 用 `System.Text.Json`；两者通过 camelCase 命名保持互通（已验证 13/13）。
- 命令：`probe` / `get_status` / `get_part_state` / `get_logs` / `get_exception` / `undo_last` / `shutdown_agent` / `load_and_run` / `run_plugin`。
- 兼容：保留纯文本 `PING` → `PONG|<pid>` 探针。

### 环境识别
`NxInstallFinder` 多位置检索注册表（HKLM/HKCU、Siemens/Unigraphics、WOW6432Node、Uninstall）与环境变量（UGII_BASE_DIR/ROOT_DIR），候选统一经文件验证（ugraf.exe + NXOpen.dll），版本优先 NX12.0.x。不把任何单一键视为固定标准。

### DLL 版本隔离（第二/三阶段）
.NET Framework 默认 AppDomain 无法单独卸载 `Assembly.LoadFrom` 的程序集，因此测试插件按 `Builds/Build_001`、`Build_002`... 版本化目录部署，避免覆盖已加载 DLL。

### 可观测性：结构化日志与执行轨迹（2026-12-14 起）
插件通过 `AgentTrace.Emit` 在关键点主动埋点。采集由 `PluginExecutor` 在一次调用前 `BeginCapture`、`finally` 中 `EndCapture`，成功与异常路径都取回轨迹。轨迹随响应 `data.trace` 返回，同时由 `AgentLog.TraceEvents` 落盘到 `%TEMP%\NX.LiveDebug.Agent.log`，与 `CMD`（命令开始/结束/耗时）、`SNAP`（快照摘要）、`ERROR`（异常）日志共享 `rid` 关联 ID。宿主仅凭 `nx_get_logs` 即可还原执行路径。详见 [LOGGING-AND-TRACE.md](LOGGING-AND-TRACE.md)。

VS 断点调试已降级为逃生通道（脚本在 `tools/legacy/`），不再是核心闭环依赖。

## 已实现
- 插件编译（`build`）/ 版本化部署（`deploy`，Build_XXX 隔离目录）。
- `load_and_run` / `run_plugin`：`Assembly.LoadFrom` + 显式入口定位 + 签名校验 + `AssemblyResolve` 依赖解析 + 主线程反射调用。
- 执行前后模型快照对比与完整异常堆栈（含 `TargetInvocationException.InnerException`）。
- MCP STDIO Server（13 工具）与 Codex 配置。
- 测试断言引擎（`eq` / `ne` / `gt` / `gte` / `lt` / `lte` / `delta` / `same`）。
- 结构化日志与执行轨迹（日志主线）。
- 独立 NX 实例启动与多实例管道隔离。

## 可选逃生通道（非核心）
- VS 断点附加脚本（`tools/legacy/Attach-VS.ps1` / `Set-VSBreakpoint.ps1`）：仅在需要单步/运行时改值时使用。
