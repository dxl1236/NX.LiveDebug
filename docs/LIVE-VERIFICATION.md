# 实机验证报告（NX 12.0.2）

> 本报告按时间累积记录 2026-12-13 起的多轮真机验证；早期章节的"待验证/已知限制"可能已被后续章节与后续提交取代。
> **当前状态与已验证能力索引见 [STATUS.md](STATUS.md)**；文档中的过时结论已就地标注。
> 下面正文为 2026-12-13 首轮记录（保留原始口径，便于追溯）。
> 所有"✅ 通过"项均有本机会话的实际命令输出为证；未执行项明确标注，不以方案设计冒充验证结果。
> 第一轮（17:00，PID 30584）：第一、二阶段；第二轮（17:55，PID 25440，用户重启并重新加载新版 Agent 后）：第三、四、五阶段收尾与建模 delta=1 完整闭环。

## 一、验证环境

- **第一轮**：NX PID **30584**，工作部件 `ASSA`（`E:\Part_Temp\ASSA.prt`），17:00 完成第一、二阶段验证。
- **第二轮**：NX PID **25440**（用户退出旧实例、重启 NX 12.0.2 并 Ctrl+U 重新加载 `Builds/Agent/NX.LiveDebug.Agent.dll`），17:54:45 Agent 启动：
  ```
  Dispatcher initialized. ThreadId=1 Handle=8193366
  Pipe server started. Name=NX.LiveDebug.25440
  NX.LiveDebug.Agent started. Pipe=NX.LiveDebug.25440 OwnerThread=1
  ```
  当前工作部件仍为 `ASSA`（`E:\Part_Temp\ASSA.prt`），Body 数 1，Feature 数 8。
- 第二轮加载的是**含 `undo_last` 命令的新版 Agent**；示例插件为 `Builds/Build_002`（含建块前可见撤销标记）。

## 二、逐条验证结论

### 第一阶段：基础通信闭环

| 项 | 命令 | 结论 | 实测证据 |
|---|---|---|---|
| 环境识别 | `detect` | ✅ 通过 | 识别 NX 12.0.2.9，`E:\Program Files\Siemens\NX 12.0` |
| 进程枚举 | `list` | ✅ 通过 | PID 30584，pipeName `NX.LiveDebug.30584` |
| Named Pipe + JSON 收发 | `probe 30584` | ✅ 通过 | `success:true`，`"Agent online."` |
| NX 状态真机读取 | `status 30584` | ✅ 通过 | `nxVersion=12.0.2.9`，`workPart=ASSA`，`bodyCount=1`，`featureCount=8` |
| 模型快照真机读取 | `part 30584` | ✅ 通过 | `snapshot.partName=ASSA`，含真实 Body/Feature 计数与时间戳 |
| 日志读取 | `logs 30584` | ✅ 通过 | `success:true`（返回 Agent 日志尾部） |
| 异常查询 | `exception 30584` | ✅ 通过 | `success:true` |
| 文本探针兼容 | `ping 30584` | ✅ 通过 | PONG 兼容路径保留 |

**关键结论**：`status`/`part` 的 NX API 调用经 `NxMainThreadDispatcher.Invoke` 在 NX UI 主线程（ThreadId=1）成功执行并返回真实数据——此前"待实机验证"的主线程调度可靠性、net462 与 NX CLR 匹配、`Session.Parts.Work` 真实返回三项，全部**落实为通过**。

### 第二阶段：插件自动加载与执行

命令：
```bash
dotnet $HOST exec 30584 Builds/Build_001/NX.LiveDebug.SamplePlugin.dll
```
（使用默认 typeName=`NX.LiveDebug.SamplePlugin.PluginEntry`、methodName=`Run`、context=`{}`，即只读自检）

| 项 | 结论 | 实测证据 |
|---|---|---|
| Assembly.LoadFrom 加载 | ✅ 通过 | 日志 `AssemblyResolve hooked. PluginDir=...\Build_001` |
| 反射定位并调用入口 | ✅ 通过 | `result.typeName=...PluginEntry`，`methodName=Run` |
| 主线程执行 | ✅ 通过 | `result.executedOnMainThread=true` |
| 插件返回真实 NX 数据 | ✅ 通过 | `returnValue={"success":true,"mode":"probe","workPart":"ASSA","bodyCount":1,"featureCount":8,"nxAssemblyVersion":"12.0.2.9"}` |
| 执行前后快照 | ✅ 通过 | `beforeSnapshot`/`afterSnapshot` 均捕获，partName 均为 ASSA（只读测试模型无变化，符合预期） |
| 执行耗时 | ✅ 记录 | `elapsedMs=3` |

**关键结论**：第二阶段完整闭环（Host → Named Pipe → Agent → 主线程调度 → Assembly.LoadFrom → 反射调用 → 真实 NX API → 前后快照 → 返回 Host）已真机跑通。

### 第三阶段：模型验证 / 断言引擎（第二轮 PID 25440 真机通过）

命令（建块并断言特征数 +1）：
```bash
dotnet $HOST verify 25440 Builds/Build_002/NX.LiveDebug.SamplePlugin.dll \
  NX.LiveDebug.SamplePlugin.PluginEntry Run \
  '{"mode":"create_block","confirm":"true"}' \
  '[{"field":"featureCount","op":"delta","expected":1,"description":"建块后特征数加1"}]'
```

| 项 | 结论 | 实测证据 |
|---|---|---|
| 建块前基线快照 | ✅ 通过 | `beforeSnapshot.partName=ASSA`，`bodyCount=1`，`featureCount=8` |
| 建块后快照 | ✅ 通过 | `afterSnapshot.bodyCount=2`，`featureCount=9` |
| delta=1 断言判定 | ✅ 通过 | `assertion.passed=true`，`passedCount=1/1`，`actualBefore=8`、`actualAfter=9` |
| 主线程执行 | ✅ 通过 | `result.executedOnMainThread=true` |
| 执行耗时 | ✅ 记录 | `elapsedMs=2079` |
| 模型恢复（undo） | ✅ 通过 | `undo 25440` → `message="Undone to last visible mark."`，恢复后 status `bodyCount=1`、`featureCount=8`，与基线一致 |

**关键结论**：断言引擎能基于真实前后快照正确判定"功能正确"（此前只读场景已验证能正确判定"功能失败"），且建块—断言—撤销全流程**未留下任何几何改动**，用户 `ASSA.prt` 完全恢复到测试前状态。第三阶段完成，此前"建模 delta=1 闭环待验证"这一唯一剩余项就此关闭。

### 第四阶段：MCP Server 接入（第二轮真机通过）

- **协议帧**：`initialize`/`tools/list` 合规，13 个工具全部列出且 inputSchema 合法。
- **全工具冒烟**：经 MCP stdio 批量调用 11 个非干扰性工具（跳过 `nx_launch_instance` 会启动新 NX、`nx_undo_last` 无建块时会误撤用户操作），**11/11 全部 `isError=false`**：
  `nx_detect_installations`、`nx_get_status`、`nx_probe`、`nx_get_model_state`、`nx_get_part_snapshot`、`nx_get_logs`、`nx_get_last_exception`、`nx_build_project`、`nx_deploy_plugin`、`nx_run_plugin`、`nx_verify_plugin`（`asserted=true`）。
- **真机链路**：`nx_get_model_state` 返回 NX 12.0.2.9 / ASSA / bodyCount=1 / featureCount=8；`nx_verify_plugin` 断言 `passed=true` 且 `executedOnMainThread=true`。
- 详见 [MCP-SERVER.md](MCP-SERVER.md)。

### 第五阶段：调试附加（已降级）+ 独立 NX 实例

> **口径变更（2026-12-14）**：调试主线已改为**结构化日志与执行轨迹**（`AgentTrace.Emit` + `AgentLog`），日常闭环不再依赖 VS 断点。以下 5.1 为历史真机证据，脚本已移至 `tools/legacy/`，仅在需要单步/改值时作为逃生通道。新机制见 [LOGGING-AND-TRACE.md](LOGGING-AND-TRACE.md)。

#### 5.1 VS 断点真正命中（历史验证：18:54 真机通过，PID 25440；现已降级为逃生通道）

此前仅完成"脚本语法校验 + 列出模式"，本轮补齐真正的断点命中闭环。

- **断点可绑定性障碍**：现有 `Build_002`/`ErrorProbe` 的 DLL/PDB（17:10 及更早）与当前源码（18:02 加了 `throw_test`/`ThrowUnhandled`，行号后移约 20 行）版本不一致，VS 按当前源码打的断点会因校验和不匹配而空悬；同名程序集又无法热替换。
- **解法**：新建全新程序集 `NX.LiveDebug.VsDebugProbe`（`Builds/VsDebugProbe/`），纯托管探针（不调用 NX API、不引用 Contracts），DLL/PDB/源码同一次编译、路径一致（PDB 指向 `Builds/VsDebugProbe/VsDebugEntry.cs`）。
- **操作**：用户在 VS 2022 打开 `VsDebugEntry.cs`，"调试→附加到进程"选 `ugraf.exe` PID 25440（代码类型=托管），在第 15/18/21 行按 F9，`exec` 触发后命中断点、查看 `marker`/`step` 变量、F10 单步、F5 放行。
- **真机证据**：`exec` 命令 `startedAt=18:54:03` → `finishedAt=18:55:47`，`elapsedMs=104209`（约 104 秒，正是主线程被断点暂停、查看变量与放行的时长）；`returnValue` 含 `marker=VS_DEBUG_PROBE_HIT`、`step=2`、`echo={"tag":"bp-hit-test-1853"}`，精确回传本次触发 tag，证明命中的是这次调用；`executedOnMainThread=true`，前后快照 bodyCount=1/featureCount=8 未变。

**结论（历史）**：VS 附加 → 加载符号 → 源码断点绑定 → 命中暂停 NX 主线程 → 查看变量/单步 → F5 恢复 → `exec` 正常返回，全链路真机走通。该能力现已降级为逃生通道，日常排查改用结构化轨迹与日志（见 5.3）。

#### 5.2 独立 NX 实例（脚本实跑，`launch` 启动进程已验证，完整闭环待人工）

- `Attach-VS.ps1`：Parser 语法校验通过，实跑正确列出 NX 进程、定位 VS 2022、给出手动附加步骤。
- `Launch-NX.ps1`：Parser 语法校验通过；Host `launch` 命令真机启动第二个 NX 实例（PID 19260，测试后已关闭，用户原实例未受影响）。在独立实例内加载 Agent 跑完整测试仍需人工 Ctrl+U。
- 详见 [DEBUGGING-AND-INSTANCES.md](DEBUGGING-AND-INSTANCES.md)。

## 三、本轮发现并修复的真实 Bug

真机验证暴露了九个纯离线测试无法发现的问题，均已修复并重新编译验证：

**第一轮（第一、二阶段）**：
1. **Host 命令名映射缺失**：Agent 侧命令为 `get_status`/`get_part_state`/`get_logs`/`get_exception`/`shutdown_agent`，但 Host 的 `CmdAgentCommand` 仅对 `exception` 做了映射，其余原样透传，导致 `status`/`part`/`logs`/`shutdown` 被 Agent 拒绝为 `Unsupported command`。
   - 修复：在 `src/NX.LiveDebug.Host/Program.cs` 建立完整的 Host 短命令 → Agent `get_` 命令映射表。
2. **exec 默认 typeName 错误**：默认值为 `TestPlugin.PluginEntry`，但示例插件实际类型为 `NX.LiveDebug.SamplePlugin.PluginEntry`。修复为实际命名空间。

**第二轮（第三、四、MCP）**：
3. **MCP inputSchema 少一层大括号**：`nx_verify_plugin`/`nx_run_plugin` 的 `properties` 参数缺首尾 `{}`，导致 `tools/list` 时整帧 JSON 解析失败。修复：补大括号，并给 `HandleLine` 加异常保护避免单工具异常拖垮服务器。
4. **MCP 工具返回 PascalCase 不一致**：统一为 camelCase，与 CLI 输出一致。
5. **无 BOM UTF-8 中文脚本被 PS 5.1 按 GBK 误读**：`Attach-VS.ps1`/`Launch-NX.ps1` 转 UTF-8 with BOM。
6. **PowerShell `$Pid` 只读自动变量冲突**：参数改名为 `$TargetPid`。
7. **launch 子进程继承 stdout 句柄**：`NxProcessManager.Launch` 重定向 stdout/stderr 并异步 draining，避免调用方管道挂起。

## 六、追加验证：异常与失败链路（18:05，PID 25440 真机通过）

此前的 `exception`/`get_exception` 测试都返回空，异常链路只是代码就绪、零真机证据。本轮补齐——这是 Codex"分析失败→改代码→再测"闭环的前提。

### 6.1 真机结论

| 路径 | 触发方式 | 结论 | 实测证据 |
|---|---|---|---|
| 插件内部异常 | `exec ... Run '{"mode":"throw_test"}'` | ✅ 通过 | `returnValue={"success":false,"errorType":"System.InvalidOperationException","message":"throw_test: 插件内部预期异常"}`；Agent 层 `success:true`（执行本身成功，插件报告业务失败） |
| 异常穿透到 Agent | `exec ... ThrowUnhandled '{}'` | ✅ 通过 | `success:false`，`error.type=System.ApplicationException`（真实类型），`error.stackTrace` 非空（首行 `Control.MarshaledInvoke`） |
| 异常记录 | `exception 25440` | ✅ 通过 | `get_exception` 返回完整文本，含 `System.ApplicationException: ThrowUnhandled:...` 与堆栈 |
| 异常后存活 | `probe` + `status` | ✅ 通过 | probe 返回 `Agent online.`；status 仍 `bodyCount=1`/`featureCount=8`，模型未改 |

结论：异常从插件抛出 → 反射包装 `TargetInvocationException` → `PluginExecutor.Unwrap` 展开为真实异常 → `NxCommandHandler` 记录 `_lastError` 并填充 `response.Error.stackTrace` → Host 输出——**全链路真机走通，且 Agent 不崩溃、可持续服务**。

### 6.2 真机证实的重要工程事实：同名程序集无法热替换

验证初期用 `Build_003`（与已加载的 `Build_002` **同名** `NX.LiveDebug.SamplePlugin.dll`）新增异常入口，但执行时 `returnValue` 仍是旧版 probe 结果——`Assembly.LoadFrom` 对同名程序集返回了首次加载的版本，新 DLL 被忽略。这**真机印证了实施方案第七章的设计约束**：不能靠覆盖同名 DLL 更新插件，必须用版本化目录 + 不同程序集身份（或重启 NX）。

处理方式：临时编译 `NX.LiveDebug.ErrorProbe`（新 AssemblyName）作为异常探针，首次加载成功，两个入口均按预期执行。该 DLL 保留在 `Builds/ErrorProbe/` 供复现。

### 6.3 阶段口径校正（历史记录）

> 本节记录 12-13 当时的口径校正；其中 VS 断点项已于 12-13 18:54 补做真机验证并通过，12-14 起降级为逃生通道（见 5.1）。独立实例项仍未验证。

当时 README/报告称"五阶段全部真机通过"存在两处偏乐观口径，故作校正：

- **VS 断点调试**：当时仅完成"脚本语法校验 + 列出模式实跑"。→ **后续已于 18:54 真机通过**（`exec` 挂起 104 秒期间命中断点、查看变量、单步，F5 后正常返回，见 5.1）；现作为可选逃生通道，脚本在 `tools/legacy/`。
- **独立实例完整闭环**：仅验证"`launch` 能启动第二个 NX 进程"，**仍未在独立实例内加载 Agent 跑完整测试**（需人工 Ctrl+U），见第八节 P2。

其余"模态对话框阻塞、超时/取消机制、Startup 自动加载格式"同样归入"待验证/需人工配合"，见第八节。

## 七、已知限制（未阻断，记录在案）

1. **重复 Ctrl+U 加载会刷管道占用错误**：`AgentPipeServer` 的 `maxNumberOfServerInstances=1`。加载成功前多次按 Ctrl+U 会启动多个 Agent 实例争抢同名管道，失败实例每 500ms 写一次"所有的管道范例都在使用中"（第一轮 16:58:02–09 观察到 15+ 条）。成功实例启动后管道稳定、功能不受影响，只是历史错误堆栈占据 `get_logs` 前若干行。
   - 影响：日志可读性，非功能正确性。改 Agent 需再次重启 NX，收益低于代价，当前不改。
2. **模型快照字段**：`bodyCount`/`featureCount`/`partName`/`partFullPath` 已真机验证；`solidBodyCount`/`sheetBodyCount` 于 2026-12-14 20:45 真机验证返回非 0（`solidBody=1`/`sheetBody=0`，见第九节），P3 补全生效。`objectCount` 已于 2026-12-14 修复（`CycleAll` 反射遍历，见第十节），后续真机多次返回非 0（如 `_asm1.prt` 为 1823）；断言可直接使用全部数值字段（`bodyCount`/`solidBodyCount`/`sheetBodyCount`/`featureCount`/`objectCount`）。
3. **建模测试用的是可见撤销标记**：`create_block` 通过 `SetUndoMark(Visible,...)` + `undo_last`（`UndoToLastVisibleMark`）恢复。若测试期间用户在 NX 内插入了其他可见标记或手工操作，undo 可能连带撤销——因此建模测试应在专用测试会话执行，不在用户正在编辑的部件上做。

## 八、待实机验证项（含需人工配合项）

> 以下为 2026-12-13 的原始待办清单，后续多轮验证已关闭多数项；**当前有效状态以 [STATUS.md](STATUS.md) 为准**。

五阶段主体功能已全部真机通过，异常与失败链路已补齐。以下按价值排序，非交付阻断项：

1. ~~**VS 断点真正命中**（P1）~~ → **已真机通过（18:54，见 5.1）**，但 2026-12-14 起**已降级为逃生通道**：调试主线改为结构化轨迹与日志，脚本移至 `tools/legacy/`。
2. **独立 NX 实例完整闭环**（P2，需人工 GUI）：`launch` 独立实例 → Ctrl+U 加载 Agent → 在独立实例内跑建块+断言+undo → 验证多实例管道 `NX.LiveDebug.<pid>` 互不串。当前仅验证"`launch` 能启动进程"。
3. ~~**快照字段补全**（P3，可自主）~~ → **已完成**：`solidBodyCount`/`sheetBodyCount` 见第九节，`objectCount` 见第十节，后续真机多次验证非 0。
4. **模态对话框期间的调度阻塞行为** → 行为与 Host 超时兜底已记录于 [TROUBLESHOOTING.md](TROUBLESHOOTING.md)「模态对话框阻塞 / Host 超时」；尚未专门构造 NX 模态对话框做自动化复现（需人工 GUI）。
5. ~~**测试超时 / 取消机制**~~ → **已实现并真机验证**：Host 侧超时 `NXLIVEDEBUG_EXEC_TIMEOUT_MS`（默认 300000 ms）；Agent 侧 `nx_cancel_plugin` 协作式取消（2026-12-19 全量回归通过），说明见 README「已知限制与注意事项」。
6. **NX Startup 自动加载 Agent 格式** → 调研结论与部署方式见 [INSTALLATION.md](INSTALLATION.md)「自动加载 Agent（NX 启动时）」；真机验证状态见 [STATUS.md](STATUS.md)。
7. `nx_attach_debugger` MCP 工具未纳入 17 工具集（VS 附加脚本现位于 `tools/legacy/Attach-VS.ps1`，仅作逃生通道）。

## 九、结构化日志与执行轨迹（2026-12-14 实现，真机已通过）

> **真机验证结论（20:38–20:46，PID 16984，NX 12.0.2.9）**：五项测试全部通过，验证主线已从"VS 断点"正式切换为"结构化日志 + 执行轨迹"。详见下方"真机验证结果"。

代码改动（编译 0 警告 0 错误）：

- `Contracts/AgentTrace.cs`：静态埋点 API（`BeginCapture`/`Emit`/`EmitValue`/`EndCapture`），线程安全、失败不影响插件。
- `Contracts/TraceEvent.cs`：`seq`/`stage`/`message`/`fields`/`timestamp` DTO。
- `Contracts/Response.cs`、`PluginExecResult.cs`：`data.trace` 与 `result.trace` 字段，异常路径同样填充。
- `Agent/PluginExecutor.cs`：调用前 `BeginCapture`、`finally` 中 `EndCapture` 并落盘，成功/异常路径都保留轨迹。
- `Agent/AgentLog.cs`：结构化字段、请求关联 ID（`rid`）、`CMD`/`SNAP`/`TRACE` 分类、快照摘要、轨迹落盘。
- `Agent/NxCommandHandler.cs`：每条命令自动记录开始/结束/耗时/成功与否，异常路径带回轨迹。
- `SamplePlugin/PluginEntry.cs`：入口、probe、建块、异常各路径的埋点范例。

### 真机验证结果（2026-12-14 20:38–20:46，PID 16984）

用户 Ctrl+U 加载新版 Agent 后逐项验证，全部通过：

| # | 测试 | 结果 | 关键证据 |
|---|---|---|---|
| 1 | `probe` / `status` | ✅ | Agent 在线，pipe=`NX.LiveDebug.16984`，NX 12.0.2.9，工作部件 `ASSA.prt`，body=1/feature=13，主线程调度正常 |
| 2 | `exec` probe 模式 | ✅ | `data.trace` 返回 3 条埋点（`entry`/`Run entered` 含 `mode`/`confirm`/`capturing`，`probe`/`session acquired`，`probe`/`probe result built` 含 `bodyCount=1`）——**中断点才能拿到的中间变量，纯靠日志链路回传** |
| 3 | `get_logs` | ✅ | `[CMD]`（rid + 耗时 + traceEvents 计数）、`[SNAP]`（前后快照摘要）、`[TRACE]`（逐条埋点 `seq=1/2/3`）完整落盘，同一 `rid` 贯穿 |
| 4 | `exec` throw_test | ✅ | 抛异常前写入的 `error`/`about to throw expected exception`（`type=System.InvalidOperationException`）仍随 `result.trace` 回传——**证明 `finally` 的 `EndCapture` 在异常路径不丢轨迹** |
| 5 | `part` / `exception` / `probe` | ✅ | 快照 `solidBodyCount=1`/`sheetBodyCount=0` 真机非 0（P3 生效）；异常链正常；执行后 Agent 仍存活 |

**结论**：插件内部执行位置与变量值已能随响应 + 日志双通道回传，异常路径同样不丢——"仅凭日志还原执行过程"的目标达成，VS 断点不再是自动化闭环的依赖。

### 真机发现并修复：Dictionary 序列化互通 bug

- **现象**：首次 `exec` 报 `The JSON value could not be converted to Dictionary<string,string> ... $.data.result.trace[0].fields`。
- **根因**：Agent 侧 `DataContractJsonSerializer` 将 `Dictionary<string,string>` 编码为 `[{"Key":..,"Value":..}]`，Host 侧 `System.Text.Json` 按 camelCase 期望 `{"name":..,"value":..}`——两侧对 Dictionary 的编码约定不同。
- **修复**：`TraceEvent.Fields` 改为 `TraceField[]`（`{name,value}` 具名对象数组，两侧序列化器均正确互通）；`TraceField` 加只写 `Key` setter 兼容旧格式；`AgentLog.TraceEvents` 遍历随之调整。修复后旧格式与新格式均可读，无需重载当前 NX 会话即可验证。
- **遗留（已在第十节修复）**：响应 JSON 中 `sequence` 字段曾显示 0，根因是 `System.Text.Json` 忽略 `[DataMember]`、按属性名 camelCase 找 `sequence`，而序列化输出是 `seq`。已把属性 `Sequence` 改名为 `Seq`（camelCase 即 `seq`），见第十节。

详见 [LOGGING-AND-TRACE.md](LOGGING-AND-TRACE.md)。

## 十、 robustness 补强：objectCount / sequence / 协作式取消（2026-12-14 21:00–21:15，编译通过，待重载验证）

用户要求"完成所有项"，本轮自主完成三项代码补强，全解决方案编译 0 警告 0 错误。均需重载新版 Agent 后真机验证；新版已部署到 `Builds/Agent_v3/`。

### 10.1 objectCount 恒为 0 的根因与修复
- **根因**：原实现用 `UFConstants.UF_all_types` 常量 + `CycleObjsInPart(partTag, type, ref tag)`。经**三重权威核实**——`NXOpen.UF.xml` 文档、`UGOPEN/uf_obj.h` 头文件、`System.Reflection.Metadata` 只读解析 `NXOpen.UF.dll` 元数据——确认 **NX 12.0 的 `UFConstants` 中根本不存在 `UF_all_types` 字段**（只有 `UF_RLIST_ALL_TYPES`），且 `CycleObjsInPart` 需要 type 参数。
- **修复**：改用 `UFObj.CycleAll(Tag partTag, Tag currentTag) -> Tag`（元数据解码确认的真实签名），通过返回值推进迭代、`Tag.Null` 结束，无需任何 type 常量。反射委托缓存，成员缺失时安全返回 0。编译通过；真机非 0 待重载验证。

### 10.2 sequence 字段显示 0 的根因与修复
- **根因**：`TraceEvent.Sequence` 标 `[DataMember(Name="seq")]`，Agent 侧 `DataContractJsonSerializer` 输出 `seq`；Host 侧 `System.Text.Json` 忽略 `DataMember`、按属性名 camelCase 找 `sequence`，匹配失败 → 0。
- **修复**：属性改名为 `Seq`（camelCase = `seq`），两端一致。用最小 JSON 往返程序双重验证：新格式 `{"seq":3}`→`Seq=3`、旧格式 `{"Key","Value"}`→`Name/Value` 均正确。

### 10.3 协作式取消 + 超时机制
- **现实约束**：NXOpen 调用必须在 UI 主线程同步执行，无法安全强杀运行中的插件（会破坏模型状态）。Host 侧已有超时（`NXLIVEDEBUG_EXEC_TIMEOUT_MS`，默认 5 分钟）兜底。
- **实现**：新增 `Contracts/AgentCancellation.cs`（`IsRequested`/`Request`/`Reset`/`ThrowIfRequested`，Interlocked 线程安全）；`AgentPipeServer` 改为**每连接独立线程 + `maxNumberOfServerInstances=4`**，使 cancel 能与运行中的 exec 并发送达（pipe 所有权移交客户端线程，含生命周期修正）；`NxCommandHandler` 新增 `cancel`/`get_runtime_status` 命令（不调度主线程）；`PluginExecutor` 执行前 reset 标志；SamplePlugin 新增 `cancel_probe` 模式（有限循环轮询标志，可真机验证）；Host 新增 `cancel`/`runtime` CLI + `nx_cancel_plugin`/`nx_runtime_status` MCP 工具（**工具数 13→15**）。
- **验证**：编译通过、MCP tools/list 返回 15 个工具且含新增两项。真机并发取消验证待重载 Agent_v3 后进行。

### 10.4 run_source 融合（前提已由 selfcheck 验证，实现见第十一节）
- 当时结论：CodeDom 运行时编译的前提尚未验证，按"API 必须核实、不臆造"铁律延后，待跑 `nx-ai-bridge/selfcheck.ps1` + PART 2 Journal 决定。
- 更新：用户已在 NX 12.0.2.9 真机跑完 selfcheck（详见第十一节），前提验证通过，`run_source` 已实现。

### 10.5 交接状态（历史记录，最新状态见第十一节）
- **本轮可自主完成的已全部完成**：objectCount 修复、sequence 修复、协作式取消 + 超时、MCP 工具 15 个、编译回归、文档同步。
- **待用户配合**：① 关闭 PID 12216 的 MCP 进程后重编 Host 正式 bin；② 重启 NX 从 `Builds/Agent_v3/` Ctrl+U 加载验证；③ P2 独立实例闭环、模态对话框、Startup 自动加载；④ run_source selfcheck（**已完成，见第十一节**）。

## 十一、run_source：selfcheck 真机结论与源码级执行落地（2026-12-14 21:22–21:40）

### 11.1 前置验证：nx-ai-bridge selfcheck 真机结果
用户在 NX 12.0.2.9（PID 23100）按 Alt+F8 播放 `NxAiBridgeSelfCheck.cs`，报告 `C:\Users\Sloan\.nx-ai-bridge\reports\nx-ai-bridge-selfcheck-20261214-212240.json`（桌面另有副本）。关键字段：

| 验证项 | 结果 | 对 NXLiveDebug 的意义 |
| ----- | ----- | ----- |
| `compile`（22 个 handler） | 全部 `ok` | CodeDom（CSharpCodeProvider）在 NX 进程内可用 ✅ |
| `journal_cs` / `journal_vb` | `ok`，编译并执行成功 | 编译产物可引用 NXOpen 且能反射执行 ✅ |
| `journal_bad` | 按预期 `COMPILE_ERROR`（CS1525/CS1002 带行号） | 编译错误可结构化回传 ✅ |
| `environment.nxopen_assemblies` | 列出 NXOpen / NXOpen.UF / NXOpen.Utilities / NXOpenUI 的实际 Location | AppDomain 可抓 NXOpen 引用作编译参数 ✅ |
| `transport`（TCP 39ms / 文件 roundtrip） | `ok` | 传输层健壮（本项目仍用 Named Pipe，不受影响） ✅ |
| `ui_probe.modeless_timer_ticks` | `0` / `modeless_ok=false` | 仅影响 nx-ai-bridge 的 WinForms 定时器自泵接收端；**NXLiveDebug 不依赖它**（走 `Control.Invoke` 主线程调度），不构成阻碍 |
| `summary` | passed=61 / failed=8 / volume_mismatch=4 | 8 项失败均为第三方建模 handler 自身问题（空草图、抽壳数据、STEP 导出、多 Body 未指定），与本项目编译执行链路无关 |

结论：`run_source` 所需前提（CodeDom 可用 + NXOpen 引用可抓 + 编译产物可执行）全部验证通过，决定落地。

### 11.2 实现（复用现有链路，不引入第三方定时器机制）
- `Contracts/Request.cs`：`NxRequestPayload` 加 `sourceCode` 字段，与 `assemblyPath` 二选一。
- 新增 `Agent/SourceCompiler.cs`：CodeDom 即时编译源码字符串——引用基础 BCL + 已加载的 NXOpen 系列 + 当前 `Contracts`（使源码可用 `AgentTrace.Emit`）；MD5+GUID 唯一命名程序集规避同名冲突；自动扫描 `public static string Run(string)` 入口（或按 typeName 指定）；编译错误收集为 `SourceCompileException.Errors` 按行号返回。产物落在 Agent 目录 `SourceCache/`。
- `Agent/PluginExecutor.cs`：抽出统一 `Execute` 时序（清零取消→前快照→采集轨迹→反射调用→后快照→封装），`Run`/`RunSource` 共用；编译失败发生在快照/轨迹之前，不污染状态。
- `Agent/NxCommandHandler.cs`：新增 `run_source` 命令（主线程调度）；异常路径带回 trace；编译错误逐条写入 `Error.InnerMessage`。
- `Host/Program.cs`：`run-source <pid> <源码或.cs文件> [type] [method] [json]`。
- `Host/ToolCatalog.cs`：`nx_run_source` MCP 工具，**工具数 15→16**。
- **设计取舍**：未移植 nx-ai-bridge 的 WinForms 定时器自泵（selfcheck 实测本机不工作），继续复用 NXLiveDebug 已真机验证的 `NxMainThreadDispatcher.Invoke`。

### 11.3 验证状态（诚实口径）
- **已完成**：全解决方案编译到临时目录 0 警告 0 错误；MCP `tools/list` 返回 16 个工具且含 `nx_run_source`；文档同步。
- **待真机验证**：需关闭锁定正式 bin 的 PID 12216 后重编，并从新目录 Ctrl+U 加载含 SourceCompiler 的 Agent，再用 `nx_run_source` 跑一段只读源码确认编译执行链路。
- **遗留**：Host 正式 bin 仍被 PID 12216（用户 Codex MCP 进程）锁定，本轮改动只在源码 + 临时 bin `Builds/_verify_20261214/bin/`。
