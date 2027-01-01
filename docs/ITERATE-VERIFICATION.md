# `nx_iterate_plugin` 真机验证报告（2026-12-18）

> 一页结论：一站式迭代工具 `nx_iterate_plugin` 真机验证暴露两处真 bug，均已定位修复；修复后在 NX 12.0.2 实机跑通 build→deploy→run→前后快照断言全链路，模型经 undo 完整恢复。改动已合并分歧并推送 `master`（`06172a2`）。

## 一、结论速览

| 项 | 结论 |
|---|---|
| 工具初始状态 | ❌ 不可用：`nx_build_project` 报 `Ambiguous project name`，run 段管道连接失败 |
| 根因 | 两处真 bug（详见第二节），均为上一轮改造引入 |
| 修复后状态 | ✅ 6/6 probe 稳定；`nx_iterate_plugin` 全链路通过；断言满足；undo 恢复基线 |
| 交付 | ✅ 提交 `06172a2` 已推送 GitHub，本地/远程一致，编译 0 警告 0 错误 |

## 二、发现的两处真 bug

**Bug 1 — 唯一程序集名构建失败**
`BuildManager` 用 `-p:AssemblyName=<唯一名>` 编译，这是 MSBuild **全局属性**，会传播到项目引用 `NX.LiveDebug.Contracts`，导致两个项目同名、NuGet 还原报 `Ambiguous project name`。实测排除另两条路（`--no-restore + BuildProjectReferences=false` 仍失败；注入 props 被 csproj 显式声明覆盖）。

**Bug 2 — Agent 管道闭包竞态 + 实例泄漏**
`AgentPipeServer.ServerLoop` 用 `delegate { HandleClient(pipe); }` 捕获循环变量，随后 `pipe = null`（本意标记所有权移交）。匿名委托捕获的是变量本身，新线程可能读到 null → `ArgumentNullException: 参数名 stream`；异常路径下新建实例未释放 → `IOException: 所有的管道范例都在使用中`。此为"并发管道"改造引入，旧单线程版无此问题。

> 关键教训：`Ctrl+U` 重新加载 DLL **不能**清除旧程序集的 server loop 线程；必须**真正退出 NX 进程**再启动，否则新旧 loop 竞争同名管道 `NX.LiveDebug.<pid>`，连接随机分给好坏两个 server，probe 时好时坏（实测 4 成功/2 失败）。

## 三、修复内容

| 文件 | 改动 |
|---|---|
| `SamplePlugin.csproj` | 新增条件属性消费 `LiveDebugBuildIdentity`，只改插件自身程序集名，不污染 ProjectReference |
| `BuildManager.cs` | 改传 `-p:LiveDebugBuildIdentity=`，返回唯一名 DLL 真实路径 |
| `AgentPipeServer.cs` | 用独立局部变量交给闭包 + `ownershipTransferred` 标志配合 `finally` 释放，同时解决 null 竞态与实例泄漏 |
| `Agent.csproj` | 加同样的条件属性，编译唯一名 `NX.LiveDebug.Agent.v5.dll`，部署到 `Builds/Agent_v5/` |
| `ToolCatalog.cs` / `README.md` / `ARCHITECTURE.md` / `MCP-SERVER.md` | 同步正确实现、工具数 16→17、`nx_iterate_plugin` 用法与前提 |

## 四、真机验证结果（NX PID 26852，部件 `ASSA_dwg`）

| 验证项 | 结果 | 实测证据 |
|---|---|---|
| probe 稳定性 | ✅ | 连跑 6 次 **6/6 成功，0 异常**（PID 26852，日志仅一次干净启动 `NX.LiveDebug.26852`） |
| `nx_iterate_plugin(probe)` | ✅ | `isError=false`，build→deploy→run 全通；`executedOnMainThread=true`；`objectCount=1552`（非 0）、`trace seq=1`、NX `12.0.2.9` |
| `nx_iterate_plugin(create_block + delta=1 断言)` | ✅ | `isError=false`；`bodyCount 0→1`、`solidBodyCount 0→1`、`objectCount 1552→1603`，断言满足 |
| `nx_undo_last` 恢复 | ✅ | 回到基线 `bodyCount=0 / objectCount=1552`，测试块已撤销，模型无残留 |

> 说明：`create_block` 需 `mode=create_block` **且** `confirm=true` 双条件才建块（安全护栏）；缺一即走只读 probe。首次仅传 `mode` 时实测走成 probe、断言正确报失败，验证了护栏与断言机制均有效。

## 五、提交与分歧处理

验证期间本地 `5ea7067` 与远程 `fdaaef6` 出现平行分歧（同一父提交、提交信息相同但 hash 不同，系期间外部提交所致）。本地为含全部修复的 superset：普通 push 被拒（non-fast-forward），**未强推**；改用 `git merge origin/master`，4 个冲突文件（`README.md` / `ARCHITECTURE.md` / `MCP-SERVER.md` / `AgentPipeServer.cs`）全部保留本地完整版，合并后重编 0 错误，提交 `06172a2` 并推送成功。

- GitHub：`https://github.com/dxl1236/NX.LiveDebug`，本地 HEAD = 远程 master = `06172a2`，工作区干净。

## 六、追加：合并后全量真机回归（2026-12-18 21:12，PID 26852）

在推送后的合并版本上做了 17 工具全量回归，结果分档如下：

| 类别 | 工具 | 结果 |
|---|---|---|
| 环境/诊断 | `nx_detect_installations` / `nx_get_status` / `nx_get_model_state` / `nx_get_part_snapshot` / `nx_runtime_status` | ✅ 全部读到真实数据（NX `12.0.2.9`、部件 `ASSA_dwg`、`objectCount=1552`） |
| 日志 | `nx_get_logs(tail)` / `nx_get_logs(requestId)` / `nx_get_last_exception` | ✅ requestId 精确筛出单次请求日志行 |
| 执行 | `nx_run_plugin(probe)` / `nx_run_source(只读源码)` / `nx_verify_plugin(断言)` | ✅ `executedOnMainThread=true`；源码执行读到真实部件名；断言 `passed=true` |
| 一站式迭代 | `nx_iterate_plugin(create_block + delta=1)` | ✅ `bodyCount 0→1`、断言满足 |
| 恢复 | `nx_undo_last` | ✅ 回到基线 `bodyCount=0 / objectCount=1552` |
| 异常/取消 | `nx_run_plugin(throw_test)` / `nx_run_source(编译失败)` / `nx_cancel_plugin` | ✅ 异常类型与行号结构化返回；异常前埋点不丢；取消响应成功 |

**新发现并修复的小瑕疵**：`run_source` 编译失败时，响应 trace 混入了上一次执行的埋点。根因是编译异常在 `PluginExecutor.Execute` 的采集窗口之前抛出，命令层异常路径把 `PluginExecutor.LastTrace` 旧值填入失败响应。已在 `PluginExecutor.RunSource` 的编译 `catch` 中清空 `_lastTrace` 并重新抛出；修复已编译通过、部署为唯一名 `Builds/Agent_v6/NX.LiveDebug.Agent.v6.dll`，**待重启 NX 后 Ctrl+U 加载做真机确认**（同会话旧 loop 并存会因同名管道竞争导致连接不稳定，必须重启进程）。此瑕疵仅影响失败响应的 trace 展示，不影响 `success` / 异常类型 / 错误行号等正确性数据。

> 编译注意：用默认路径 DLL 做 `run_plugin` / `verify_plugin` 后，NX 进程持有该文件锁，直接 `dotnet build` 会因 MSB3027 失败（非代码缺陷）；改用临时 `OutputPath` 编译得 0 错误 0 警告。本轮源码改动（trace 修复）与本文档尚未提交推送。
- 验证产物 `Builds/Build_001`、`Build_002` 因当时 DLL 被 NX 占用未能删除，已被 `.gitignore` 覆盖，不入库；`Builds/Agent_v5/` 曾保留供后续使用（属历史记录，这些目录已在后续清理中移除，现标准部署为 `Builds/Agent`）。
