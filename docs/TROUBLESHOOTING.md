# 排错指南

## Host `detect` 未发现 NX
- 确认 `E:\Program Files\Siemens\NX 12.0\NXBIN\ugraf.exe` 与 `NXBIN\managed\NXOpen.dll` 存在——环境识别以文件验证为准，注册表键缺失不影响识别。
- 可设置环境变量 `UGII_BASE_DIR` 指向 NX 安装根目录作为候选补充。

## `ping <pid>` 连接超时
- 确认 PID 是 NX（`ugraf.exe`）进程，用 `list` 查看。
- 确认 Agent 已在 NX 内通过 `Ctrl+U` 加载——首次部署无法远程注入。
- 查看 `%TEMP%\NX.LiveDebug.Agent.log` 是否有启动记录与管道名。
- 管道名格式为 `NX.LiveDebug.<pid>`，PID 必须与 NX 进程一致。

## `status` / `part` 返回 Agent 错误
- 检查日志中的异常类型与堆栈；`get_exception <pid>` 可取最近异常。
- 若报主线程调度相关错误，说明 `Control.Invoke` 未被 NX 消息循环处理——这是已知待实机验证项。
- NX 模态对话框打开期间命令可能阻塞，关闭对话框后重试。

## JSON 解析错误
- Agent 与 Host 使用不同序列化器（DataContractJson / System.Text.Json），字段命名依赖 camelCase 一致。若修改 Contracts，需重新运行协议互通测试。

## `run_source` 报 CS0012（源码用 `AgentTrace` 时）

症状：源码里 `using NX.LiveDebug.Contracts;` 并调用 `AgentTrace.Emit` 时，CodeDom 报
`CS0012: 类型"System.Object"在未被引用的程序集中定义。必须添加对程序集"netstandard"的引用`。

根因：部署目录里的 `NX.LiveDebug.Contracts.dll` 被误拷成 **netstandard2.0** 版本。
`Contracts` 是多目标项目（`net462;netstandard2.0`），`SourceCompiler` 用当前加载的
`AgentTrace` 所在程序集作为编译引用；若加载到 netstandard2.0 版，其基础类型落在
netstandard facade 中，而编译引用集未包含该 facade，故报 CS0012。net462 版不存在此问题。

避免重现（三道防线，任一命中即可拦截）：

1. **部署写对版本（根本）**：Agent 目录的 `Contracts.dll` 必须取
   `src/NX.LiveDebug.Contracts/bin/Debug/net462/`，**不要**取 `netstandard2.0/` 输出。
   校验：`md5sum NX.LiveDebug.Contracts.dll` 应与 `net462/` 下文件一致（12-18 实测正确值为
   `dc0e4143a0efd6a167b60486ff96896f`，netstandard2.0 版为 `0ffc8176...`）。版本化部署目录
   被 `.gitignore` 覆盖不入库，重建部署时最容易凭 bin/Debug 默认输出拷错，需格外注意。
2. **源码编译兜底（代码）**：`SourceCompiler.BuildReferences()` 已从已加载程序集自动补入
   `netstandard.dll` facade 引用（v8 起），即使误拷 netstandard2.0 版 Contracts 也能编译通过。
   这是防复发的最后一道保险，但不能替代第 1 条——部署正确版本仍是首选。
3. **部署后冒烟验证（流程）**：每次部署新 Agent 目录后，跑一次带 `AgentTrace.Emit` 的
   `run_source` 源码（如 `public static class T { public static string Run(string c){
   NX.LiveDebug.Contracts.AgentTrace.Emit("smoke","ok"); return "ok"; } }`）。若编译成功且
   `trace` 含 `smoke` 阶段，则确认版本正确；若报 CS0012，立即回查 Contracts 框架版本。

## `run_source` 首次调用报 `CS0246` / 找不到 `NXOpen`

症状：NX 刚启动、尚未使用建模功能时，第一次 `run_source`（或 `nx_run_source`）编译报
`CS0246: 未能找到类型或命名空间名称“NXOpen”` / `CS0234`。

根因：NX 对 `NXOpen.dll` 是懒加载的，冷启动后的 `AppDomain` 中可能还没有它，旧版
`SourceCompiler` 只扫描已加载程序集，因而拿不到 NXOpen 编译引用。

修复：`SourceCompiler.BuildReferences()` 会在已加载程序集之外，额外从
`%UGII_BASE_DIR%\managed`、`%UGII_BASE_DIR%\NXBIN\managed` 及标准安装目录查找
`NXOpen.dll` / `NXOpen.UF.dll` / `NXOpen.Utilities.dll` / `NXOpenUI.dll` 并去重加入引用。
2026-12-20 的 GeomRefs Agent 已在冷启动 NX 12.0.2.9（PID 14080）上以「首次 `run_source`
直接用 `NXOpen.Features` 与 `Parts.Work`」验证通过。若仍出现，确认 `UGII_BASE_DIR` 正确且
`NXBIN\managed\NXOpen.dll` 存在。

## 插件加载失败（第二阶段）
- 确认 `NX.LiveDebug.Contracts.dll` 与插件在同一可探测目录。
- .NET Framework 默认 AppDomain 无法卸载已加载程序集——使用版本化目录（`Build_001`、`Build_002`...），不要覆盖已加载 DLL。

## 插件执行异常 / 不知错在哪一步

优先使用结构化轨迹，不要先想到断点：

1. 看 `nx_run_plugin` / `nx_verify_plugin` 响应中的 `data.trace`——最后几条 `stage` 即为出错位置；
2. 若插件抛异常，`response.error` 给出真实异常类型与堆栈，`data.trace` 仍会带回异常前的埋点；
3. 调用 `nx_get_logs <pid>` 取回同 `rid` 的日志，看 `SNAP` 前后快照与 `CMD` 耗时；
4. 信息不足时在插件里补 `AgentTrace.Emit`，重新编译部署再跑一次。详见 [LOGGING-AND-TRACE.md](LOGGING-AND-TRACE.md)。

## 需要单步执行 / 运行时改值（逃生通道）

VS 断点调试已降级：脚本在 `tools/legacy/Attach-VS.ps1` 与 `tools/legacy/Set-VSBreakpoint.ps1`。确保 DLL 与 PDB 来自同一次构建，附加到 `ugraf.exe`（代码类型选托管）。注意断点会暂停 NX UI 主线程，Host 命令会挂起直到放行。日常排查请勿依赖此方式。
