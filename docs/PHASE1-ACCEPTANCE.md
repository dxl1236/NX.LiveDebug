# 第一阶段验收清单（基础通信闭环）

目标：**打通 Host → Named Pipe → NX Agent → 查询当前工作部件** 的真实闭环。

## 文档第一阶段的五条验收标准

| # | 验收标准 | 状态 | 证据 |
|---|---|---|---|
| 1 | 能识别本机 NX12.0.2 | ✅ 已通过 | `Host detect` 实测输出 `E:\Program Files\Siemens\NX 12.0`，版本 `12.0.2.9` |
| 2 | 能连接已加载 Agent 的 NX | ⚠️ 代码就绪，待实机 | Pipe 客户端/服务端已实现；当前无运行 NX 进程，未做端到端连接 |
| 3 | 能查询当前工作部件 | ⚠️ 代码就绪，待实机 | `get_status`/`get_part_state` 已实现，用 `Session.Parts.Work.Leaf`（NXOpen.xml 核实存在）；未真机执行 |
| 4 | 能获取 NX 进程 PID | ✅ 已通过 | `Host list` 可枚举 `ugraf` 进程；Agent 响应携带 pid |
| 5 | 能正常收发 JSON 请求 | ✅ 已通过 | 协议互通测试 13/13 PASS（两种序列化器双向验证） |

## 已完成的验证（离线可复现）

- **全解决方案编译**：`dotnet build NX.LiveDebug.sln` → 0 警告 0 错误。
- **环境识别**：`detect` 准确识别 NX 安装路径与版本，去重后单一候选。
- **进程枚举**：`list` 正常运行（当前 0 个 NX 进程）。
- **JSON 协议互通**：Host 的 `System.Text.Json`（camelCase）与 Agent 的 `DataContractJsonSerializer` 双向序列化，覆盖请求/响应/错误/嵌套快照共 13 项断言，全部通过。
- **API 签名核实**：`Session.Parts`、`PartCollection.Work/Display`、`BasePart.Leaf`、`BasePart.FullPath`、`Part.Bodies`、`BodyCollection.ToArray()`、`Session.LibraryUnloadOption.AtTermination` 均在本机 `NXOpen.xml` 中核实存在。

## 待实机验证（需在有 NX 进程的机器上完成）

> 实测进展（2026-12-13 16:45）：NX 进程 PID 6256 已启动，但其中加载的是旧版 Agent（15:03 构建，无 JSON 命令服务），Named Pipe 不存在，`ping`/`probe` 超时。需关闭 NX 后用 `Builds/Agent` 下的新版 DLL 重新 Ctrl+U 加载。完整步骤见 [LIVE-VERIFICATION.md](LIVE-VERIFICATION.md)。

1. Agent 经 `Ctrl+U` 加载后能否成功创建 Named Pipe。
2. `NxMainThreadDispatcher` 的 `Control.BeginInvoke`/`Invoke` 是否真正在 NX UI 主线程执行（`TestUfUiLock` 辅助诊断）。
3. NX 消息循环是否处理 BeginInvoke；模态对话框期间是否阻塞。
4. `Session.Parts.Work` 在真实会话中返回的工作部件是否符合预期。
5. NX12.0.2 的实际 CLR/.NET Framework 版本是否匹配 net462 目标。
6. `Assembly.LoadFrom` 加载测试 DLL 时 Contracts 依赖能否正确解析。

## 第二阶段：插件自动加载与执行（代码已完成，待实机）

- `build` / `deploy` 命令：本机实测通过（编译 0 错误；部署过滤后仅 4 个自定义 DLL/PDB）。
- `exec` → `load_and_run`：Assembly.LoadFrom + 显式入口 + `AssemblyResolve`，主线程反射调用，前后模型快照。
- 协议互通：新增 PluginExecResult / before / after 字段，8/8 断言通过（累计 21/21）。
- 示例插件：`PluginEntry.Run`，默认只读自检，显式 `confirm=true` 才建块。
- 验收见 [LIVE-VERIFICATION.md](LIVE-VERIFICATION.md)。
