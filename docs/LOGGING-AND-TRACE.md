# 结构化日志与执行轨迹

## 为什么用它替代断点调试

VS 断点调试能看变量、单步，但必须人工在 GUI 里附加进程、打断点、放行，且会暂停 NX UI 主线程。这与"AI 自动编译→部署→执行→断言→纠错"的全自动闭环冲突。

本项目把调试信息获取改为**主动埋点 + 结构化日志**：

- 插件在关键位置调用 `AgentTrace.Emit` 写入变量和阶段；
- 轨迹随命令响应返回，同时落盘到日志；
- 宿主/AI 仅凭 `nx_get_logs` 和响应中的 `data.trace` 就能还原执行路径，无需附加调试器。

VS 断点仍保留为逃生通道（`tools/legacy/Attach-VS.ps1`），仅用于需要单步执行、临时改值的极端场景。

## 插件侧埋点 API

命名空间：`NX.LiveDebug.Contracts`（插件项目已通过 ProjectReference 引用，无需新增依赖）。

```csharp
using NX.LiveDebug.Contracts;

// 记录一个阶段 + 任意键值对（局部变量快照）
AgentTrace.Emit("phase", "after block created",
    "featureCount", "9",
    "bodyCount", "2");

// 记录单个数值变量
AgentTrace.EmitValue("value", "volume", 6000.0);

// 仅在采集窗口内埋点（避免无谓开销）
if (AgentTrace.IsCapturing)
    AgentTrace.Emit("debug", "detail", "x", x.ToString());
```

约定：

- `stage`：阶段名（如 `entry` / `probe` / `block` / `error`），便于按阶段过滤；
- `message`：一句话说明；
- 键值对：变量名 → 字符串值，`EmitValue<T>` 会自动 `Convert.ToString`；
- 埋点永不向调用方抛异常，采集未开启时静默忽略。

`NX.LiveDebug.SamplePlugin/PluginEntry.cs` 提供了可运行范例：入口参数、`probe` 会话信息、`create_block` 前后计数与 builder 配置、`throw_test` 异常前状态均已埋点。

## 采集生命周期

1. `PluginExecutor.Run` 在调用插件前 `AgentTrace.BeginCapture()`；
2. 插件执行期间所有 `Emit` 写入线程安全缓冲区；
3. `finally` 中 `AgentTrace.EndCapture()` 取回轨迹——**成功和抛异常路径都会取回**，异常前的埋点不丢失。

## 两条获取路径

### 1. 响应中的 `data.trace`

`nx_run_plugin` / `nx_verify_plugin` 返回的 JSON 含 `data.trace` 数组（每项含 `seq`、`stage`、`message`、`fields`、`timestamp`）。异常时 `response.error` 与 `data.trace` 同时返回。

`PluginExecResult.trace` 也会随 `data.result` 返回，内容与 `data.trace` 一致。

### 2. 落盘日志

路径：`%TEMP%\NX.LiveDebug.Agent.log`（超过 5 MB 自动轮转为 `.log.1`）。

日志行格式：

```
2026-12-14 20:20:32.123 [INFO] [rid=abc123] Command begin | command=load_and_run | requestId=abc123
2026-12-14 20:20:32.124 [SNAP] [rid=abc123] before | part=test.prt | body=1 | solidBody=1 | sheetBody=0 | feature=8 | object=12
2026-12-14 20:20:32.125 [TRACE] [rid=abc123] Run entered | seq=1 | stage=entry | mode=probe | confirm=false | capturing=True
2026-12-14 20:20:32.130 [CMD] [rid=abc123] Command end | command=load_and_run | success=True | elapsedMs=6 | traceEvents=3
```

分类说明：

| 分类 | 含义 |
|---|---|
| `CMD` | 命令开始/结束，含耗时、成功与否、轨迹条数 |
| `SNAP` | 插件执行前后的模型快照摘要 |
| `TRACE` | 插件埋点事件（逐条落盘，与 `data.trace` 一致） |
| `INFO` / `WARN` / `ERROR` | 常规信息、警告、异常 |

`rid` 为请求关联 ID（来自请求的 `requestId`），一次命令的所有日志行共享同一个 `rid`，便于过滤。

取回方式：

```bash
# CLI
dotnet run --project src/NX.LiveDebug.Host -- logs <pid>

# MCP 工具
nx_get_logs(pid=<pid>)
```

默认返回尾部 200 行（`AgentLog.ReadTail(200)`）。

## 排查示例

1. 调用 `nx_verify_plugin` 运行插件，若断言失败，先看响应里 `data.trace` 的最后几条，定位执行到哪个阶段；
2. 调用 `nx_get_logs` 取回带相同 `rid` 的日志，看 `SNAP` 前后快照差异和 `CMD` 耗时；
3. 若插件抛异常，`response.error` 给出真实异常类型与堆栈，`data.trace` 给出异常前的埋点；
4. 需要补充信息时，在插件里加 `AgentTrace.Emit`，重新编译部署再跑一次——全程无需人工附加调试器。

## 与 VS 调试的分工

| 场景 | 首选方式 |
|---|---|
| 看执行到哪一步、变量值 | 结构化轨迹（默认） |
| 自动化回归断言 | `nx_verify_plugin` + 快照 |
| 异常定位 | `data.error` + `data.trace` + 日志 |
| 单步执行、运行时改值 | VS 断点（`tools/legacy/`，逃生通道） |
