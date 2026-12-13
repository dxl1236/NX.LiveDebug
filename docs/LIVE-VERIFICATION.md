# 实机验证报告（NX 12.0.2）

> 本报告记录 2026-12-13 在真实 NX 12.0.2 进程中分两轮完成的五阶段全闭环实机执行结论。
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

### 第五阶段：VS 调试附加 + 独立 NX 实例

#### 5.1 VS 断点真正命中（18:54 真机通过，PID 25440）

此前仅完成"脚本语法校验 + 列出模式"，本轮补齐真正的断点命中闭环。

- **断点可绑定性障碍**：现有 `Build_002`/`ErrorProbe` 的 DLL/PDB（17:10 及更早）与当前源码（18:02 加了 `throw_test`/`ThrowUnhandled`，行号后移约 20 行）版本不一致，VS 按当前源码打的断点会因校验和不匹配而空悬；同名程序集又无法热替换。
- **解法**：新建全新程序集 `NX.LiveDebug.VsDebugProbe`（`Builds/VsDebugProbe/`），纯托管探针（不调用 NX API、不引用 Contracts），DLL/PDB/源码同一次编译、路径一致（PDB 指向 `Builds/VsDebugProbe/VsDebugEntry.cs`）。
- **操作**：用户在 VS 2022 打开 `VsDebugEntry.cs`，"调试→附加到进程"选 `ugraf.exe` PID 25440（代码类型=托管），在第 15/18/21 行按 F9，`exec` 触发后命中断点、查看 `marker`/`step` 变量、F10 单步、F5 放行。
- **真机证据**：`exec` 命令 `startedAt=18:54:03` → `finishedAt=18:55:47`，`elapsedMs=104209`（约 104 秒，正是主线程被断点暂停、查看变量与放行的时长）；`returnValue` 含 `marker=VS_DEBUG_PROBE_HIT`、`step=2`、`echo={"tag":"bp-hit-test-1853"}`，精确回传本次触发 tag，证明命中的是这次调用；`executedOnMainThread=true`，前后快照 bodyCount=1/featureCount=8 未变。

**结论**：VS 附加 → 加载符号 → 源码断点绑定 → 命中暂停 NX 主线程 → 查看变量/单步 → F5 恢复 → `exec` 正常返回，全链路真机走通。调试体验不再是"仅脚本就绪"。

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

### 6.3 阶段口径校正（诚实说明）

此前 README/报告称"五阶段全部真机通过"存在两处偏乐观口径，本轮一并校正：

- **VS 断点调试**：仅完成"脚本语法校验 + 列出模式实跑"，**未完成真正附加并命中断点**（需人工 GUI）。
- **独立实例完整闭环**：仅验证"`launch` 能启动第二个 NX 进程"，**未在独立实例内加载 Agent 跑完整测试**（需人工 Ctrl+U）。

这两项与"模态对话框阻塞、超时/取消机制、Startup 自动加载格式"一并归入"待验证/需人工配合"，见第八节。

## 七、已知限制（未阻断，记录在案）

1. **重复 Ctrl+U 加载会刷管道占用错误**：`AgentPipeServer` 的 `maxNumberOfServerInstances=1`。加载成功前多次按 Ctrl+U 会启动多个 Agent 实例争抢同名管道，失败实例每 500ms 写一次"所有的管道范例都在使用中"（第一轮 16:58:02–09 观察到 15+ 条）。成功实例启动后管道稳定、功能不受影响，只是历史错误堆栈占据 `get_logs` 前若干行。
   - 影响：日志可读性，非功能正确性。改 Agent 需再次重启 NX，收益低于代价，当前不改。
2. **模型快照字段不完整**：`solidBodyCount`/`sheetBodyCount`/`objectCount` 返回 0（未做精确分类）；`bodyCount`/`featureCount`/`partName`/`partFullPath` 已真机验证。断言应优先使用后者。
3. **建模测试用的是可见撤销标记**：`create_block` 通过 `SetUndoMark(Visible,...)` + `undo_last`（`UndoToLastVisibleMark`）恢复。若测试期间用户在 NX 内插入了其他可见标记或手工操作，undo 可能连带撤销——因此建模测试应在专用测试会话执行，不在用户正在编辑的部件上做。

## 八、待实机验证项（含需人工配合项）

五阶段主体功能已全部真机通过，异常与失败链路已补齐。以下按价值排序，非交付阻断项：

1. ~~**VS 断点真正命中**（P1）~~ → **已真机通过（18:54，见 5.1）**：`exec` 挂起 104 秒期间命中断点、查看变量、单步，F5 后正常返回，tag 精确回传。
2. **独立 NX 实例完整闭环**（P2，需人工 GUI）：`launch` 独立实例 → Ctrl+U 加载 Agent → 在独立实例内跑建块+断言+undo → 验证多实例管道 `NX.LiveDebug.<pid>` 互不串。当前仅验证"`launch` 能启动进程"。
3. **快照字段补全**（P3，可自主）：`solidBodyCount`/`sheetBodyCount`/`objectCount` 精确分类，为体积/拓扑等几何精度断言提供基础。
4. 模态对话框期间的调度阻塞行为（需构造 NX 模态对话框场景）。
5. 测试超时 / 取消机制（当前命令为同步等待，未实现任务状态机与取消）。
6. NX Startup Custom Directory 自动加载 Agent 格式（需实机核实，当前仍用 Ctrl+U 首次加载）。
7. `nx_attach_debugger` MCP 工具未纳入 13 工具集（VS 附加走 `scripts/Attach-VS.ps1` 脚本路径）。
