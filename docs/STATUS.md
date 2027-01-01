# 项目当前状态与验证索引

> 更新：2027-01-01 15:00。本文是当前有效状态的单一入口；历史验证文档中与方法/限制冲突的表述，以本文为准。

## 一、当前真机基线

| 项 | 状态 |
|---|---|
| NX | 12.0.2.9（`E:\Program Files\Siemens\NX 12.0`） |
| 最近验证会话 | PID 12036，`E:\Part_Temp\_asm1.prt`：15 features / 11 bodies（10 solid + 1 sheet）；恢复基线 objectCount=1798（含文字特征残留的隐藏辅助对象） |
| Agent | Named Pipe `NX.LiveDebug.<pid>` 在线；日志 `%TEMP%\NX.LiveDebug.Agent.log` |
| Host | `dotnet build` 0 错误 0 警告；`--mcp` 返回 17 个工具 |
| 一键自检 | `scripts/Smoke-Test.ps1`：只读 8 项全过；`-WriteTest` 12 项全过（建块 → 断言 → undo → 基线一致） |
| 代码状态 | `master` 与 `origin/master` 同步 |
| 本地部署形态 | 标准构建 0 警告 0 错误；`Builds/` 保留 `Agent`（标准部署）、`HolePlugin_DirectLoad`（直接加载验证）、`StartupAutoLoad`（启动自动加载样例），其余历史测试目录已清理 |

## 二、已验证能力

| 能力 | 结论 | 证据 |
|---|---|---|
| Named Pipe 通信 / Agent 生命周期 | ✅ | `LIVE-VERIFICATION.md` |
| 插件加载执行 / 版本化部署 / 唯一程序集名 | ✅ | `LIVE-VERIFICATION.md`、`ITERATE-VERIFICATION.md` |
| 模型前后快照与断言引擎（含 `objectCount`） | ✅ | `LIVE-VERIFICATION.md` 第九、十节；`Smoke-Test.ps1` `-WriteTest` |
| `run_source` 即时编译（含冷启动 `NXOpen` 引用解析、编译失败清空 trace） | ✅ | `TROUBLESHOOTING.md`、2026-12-19 全量回归、2027-01-01 冷启动验证 |
| `nx_iterate_plugin` 构建→部署→运行→断言一站式 | ✅ | `ITERATE-VERIFICATION.md` |
| 结构化日志 / 执行轨迹 / 异常链路 | ✅ | `LOGGING-AND-TRACE.md`、`LIVE-VERIFICATION.md` 第六、九节 |
| 协作式取消（`nx_cancel_plugin`）与 Host 超时 | ✅ | `MCP-SERVER.md`、README「已知限制」；模态阻塞行为见 `TROUBLESHOOTING.md` |
| 最大面中心打孔插件（实体平面面筛选 + 面内点求解 + 失败回滚 + 直接加载反馈） | ✅ | `HOLE-PLUGIN-VERIFICATION.md` §4/§7/§8；2027-01-01 自主迭代 3 轮后 `verify punch` 3/3 通过 |
| 最大面文字曲线插件（probe/create + confirm + undo + 中文） | ✅ | `FONT-CURVE-VERIFICATION.md` |
| MCP Server 17 工具与 Codex 接入 | ✅ | `MCP-SERVER.md`（Codex 图形界面需重启应用清旧缓存状态） |
| 一键自检脚本 | ✅ | `scripts/Smoke-Test.ps1`，2027-01-01 真机 8/8 只读、12/12 含写测试 |

## 三、未完成 / 待验证事项

1. **NX 启动自动加载 Agent**：`AgentEntry.Startup()` 入口与部署样例已就绪并编译通过（见 `INSTALLATION.md`「自动加载 Agent（NX 启动时）」），**尚未在本机独立 NX 实例完成启动实测**（需启动/重启 NX）；实测前仍用 `Ctrl+U` 加载。
2. **独立 NX 实例完整闭环**（P2）：`launch` 能启动进程，但"独立实例内加载 Agent → 建块断言 → undo → 多实例管道隔离"尚未完整走通。
3. **模态对话框阻塞**：行为与超时/取消兜底已文档化（`TROUBLESHOOTING.md`），尚未专门构造模态对话框做自动化复现。
4. **VS 断点调试**：仅作逃生通道（`tools/legacy/`），不在自动化主线内。
5. **`nx_attach_debugger`**：未纳入 17 工具集。

## 四、已知限制（与使用相关）

- 同一 AppDomain 内同名程序集不能热替换：用 `run_source` / `nx_iterate_plugin` 唯一名 / 重启 NX 三种方式迭代。
- 写模型测试依赖可见撤销标记 + `undo_last`；请在专用测试部件或隔离实例执行，避免误撤用户正在编辑的模型操作。
- 不要从 `src\...\bin` 直接加载 DLL 到 NX（锁文件导致 MSB3027）；优先加载 `Builds\` 副本，或用 `-p:LiveDebugBuildIdentity=<id>` 构建。
- 插件适用范围：打孔插件仅在实体体的平面面中选最大面，并用 UV 21×21 网格采样找裁剪区内点（避开缺口/内孔；极小/极窄面可能找不到带余量内点而报错）；文字插件基于"最大实体平面面（含直线边）"；不做面内障碍避让、不做钻孔与面边界最小距离的精确计算。中文字体需单文件 TTF（本机 NX 12 拒绝 `.ttc`，默认 `SimSun-ExtB`）。详见两个验收文档的"已知限制"。
- 模态对话框期间主线程命令会阻塞；`nx_cancel_plugin` 仅对轮询 `AgentCancellation.IsRequested` 的长任务有效。

## 五、文档时效

| 文档 | 状态 |
|---|---|
| `README.md` / `INSTALLATION.md` / `ARCHITECTURE.md` / `MCP-SERVER.md` / `PLUGIN-CONTRACT.md` / `LOGGING-AND-TRACE.md` / `TROUBLESHOOTING.md` | 当前有效 |
| `STATUS.md`（本文） | 当前状态单一入口 |
| `LIVE-VERIFICATION.md` | 历史累积记录：第一至八节为 2026-12-13/14 口径，已在 §7/§8 就地标注；最新结论以本文为准 |
| `ITERATE-VERIFICATION.md` / `HOLE-PLUGIN-VERIFICATION.md` / `FONT-CURVE-VERIFICATION.md` | 各自专题的验收记录，仍有效 |
| `PHASE1-ACCEPTANCE.md` | 第一阶段历史验收 |
| `DEBUGGING-AND-INSTANCES.md` | VS 调试已降级为逃生通道，仍有效 |

## 六、快速验证

```powershell
# NX 中已加载 Agent 后（只读，自动发现唯一在线实例）
.\scripts\Smoke-Test.ps1

# 含建模写测试（建块 -> 断言 -> undo -> 基线核对；需可撤销的测试部件）
.\scripts\Smoke-Test.ps1 -WriteTest
```
