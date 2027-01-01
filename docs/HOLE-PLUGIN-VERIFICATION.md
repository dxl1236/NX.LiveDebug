# 最大面中心打孔插件 —— 开发与真机验收记录

日期：2026-12-19
环境：Siemens NX 12.0.2.9（PID 21084）、Agent v8、dotnet 9.0.304
用途：以一个真实建模任务端到端验证 NX.LiveDebug 的「探查 → 编译 → 部署 → 运行 → 断言 → 恢复」闭环。

## 1. 目标

在当前工作部件的最大实体面中心打一个简单孔，并证明：
1. 插件能只读探查并正确识别最大面及其中心；
2. 打孔后生成孔特征，且孔位就是最大面中心；
3. 验证结束后用户模型可完整恢复，不留几何改动。

## 2. 插件实现

新增项目 `src/NX.LiveDebug.HolePlugin/`（加入 `NX.LiveDebug.sln`），入口 `NX.LiveDebug.HolePlugin.HoleEntry.Run(string)`，沿用统一入口约定。

- **mode=probe**（默认）：只读。遍历 `Part.Bodies` → `Body.GetFaces()` → `Face.GetEdges()` → `Edge.GetVertices(out Point3d, out Point3d)`，用每条边两端点求面的包围盒，取三个投影面积（XY / YZ / XZ）中的最大者作为该面近似面积；面积最大的面即「最大面」，其包围盒中心作为打孔中心。对平面面（本例 43×60 的大平面）该近似精确。
- **mode=punch + confirm=true**：在最大面中心打简单孔，直径 / 深度由 context 传入（默认 5.0 / 10.0）。打孔前 `session.SetUndoMark(Visible, "NXLiveDebug_MaxFaceHole")`，验证后可用 `nx_undo_last` 恢复。
- 附带 NX 原生入口 `Main` / `GetUnloadOption`，可被 `Ctrl+U` 直接加载。
- 全程 `AgentTrace.Emit` 埋点：enter / max-face-selected / punched / error。

### NX 12.0 API 核实（均来自本机 `E:\Program Files\Siemens\NX 12.0\NXBIN\managed\NXOpen.xml`，未臆造）

| 用途 | API | XML 位置 |
|---|---|---|
| 建孔构建器 | `FeatureCollection.CreateHoleFeatureBuilder(Feature)` | 356955 |
| 设置简单孔 | `HoleFeatureBuilder.SetSimpleHole(Point3d, bool, ISurface, string)` | 365356 |
| 深度 / 直径 | `SetDepth(string)` / `SetDiameter(string)` | 365270 / 365290 |
| 提交 / 销毁 | `Commit()` / `Destroy()` | 365339 / Builder 基类 |
| 取面 / 取边 / 取端点 | `Body.GetFaces()` / `Face.GetEdges()` / `Edge.GetVertices(out Point3d, out Point3d)` | 617917 / 629174 / 625672 |

说明：`nx-modeling` 技能的 `query_nxopen_api` / `execute_journal_live` MCP 工具在本会话未注册，故按该技能降级规则，改用本机 `NXOpen.xml` 核实签名，未使用 WebSearch 补签名，也未宣称 journal 真机执行。本插件的「真机执行」由 NX.LiveDebug 自身的 Agent 完成。

## 3. 真机探查结果（只读）

当前部件 1 个实体、35 个面。最大面无歧义：

| 面索引 | 类型 | 近似面积 | 包围盒 (mm) | 中心 (mm) |
|---|---|---|---|---|
| 33 | Planar | 2580 | 43 × 60 × 0 | (-21.892, 195.866, 0) |
| 1 | Planar | 1600 | 40 × 40 × 0 | (-23.392, 185.866, 30) |
| 25 | Planar | 1200 | 40 × 0 × 30 | (-13.392, 165.866, 15) |

## 4. 真机验收（nx_iterate_plugin 一站式）

构建标识 `hp...`（唯一名 `NX.LiveDebug.HolePlugin.8ede17b6eae24cf58cc20f51cc6e348e`），断言 `[{"field":"featureCount","op":"delta","expected":1}]`：

| 项 | 结果 |
|---|---|
| 唯一名构建 + 版本化部署 + 运行 | `response.success=true` |
| 断言 featureCount delta=1 | `assertion.passed=true`（16 → 17） |
| 孔位 | faceIndex=33，center=(-21.892, 195.866, 0)，直径 5、深 10 |
| bodyCount | 1 → 1（孔在同一实体上，符合预期） |
| 执行轨迹 | trace 3 个阶段：hole / hole / hole |
| 异常 | 无 |

另在固化项目前，已用 `nx_run_source` 对同一份逻辑单独跑过 probe 与 punch，结果一致（16→17）；随后 `nx_undo_last` 恢复，featureCount 回到 16。

## 5. 模型保护与残留检查

- 打孔前设可见撤销标记 `NXLiveDebug_MaxFaceHole`。
- 两轮打孔（run_source 与 iterate）后均执行 `nx_undo_last`：featureCount 17 → 16、bodyCount 恒为 1，用户模型完全恢复。
- 测试部署目录 `Builds/Build_001` 与临时探查目录 `Builds/_holeprobe` 已清理；本地 `Builds/` 下保留 `Agent`（标准部署，`Install-Agent.ps1` 生成）与 `HolePlugin_DirectLoad`（第 7 节直接加载验证用），均被 `.gitignore` 忽略、不入库。

## 6. 结论

「最大面中心打孔」插件达到验收状态：只读探查准确、打孔特征真实生成且孔位正确、断言通过、验证后模型无残留。该任务同时验证了 NX.LiveDebug 在真实建模场景下的端到端效果——按需几何探查（`docs/MCP-SERVER.md` 预设场景）、CodeDom 即时编译、唯一名构建部署、快照断言与 undo 恢复均按设计工作。

## 7. 直接 Ctrl+U 加载「没有效果」的定位与修复（2026-12-19 20:00）

**现象**：用户在 NX 中直接加载 `NX.LiveDebug.HolePlugin.8ede17b6eae24cf58cc20f51cc6e348e.dll` 后看不到任何变化。

**根因**：该 DLL 是 `nx_iterate_plugin` 生成的唯一身份测试构建，原生 `Main` 入口只执行 `mode=probe`，并且只写 `Session.LogFile`（NX 隐藏日志），既不改模型、也不弹界面；真正的打孔入口是 `Run`，必须由 LiveDebug 显式传 `mode=punch` + `confirm=true`。Agent 日志 19:51 已证明该 DLL 经 `load_and_run` 执行时打孔成功（featureCount 16→17），随后 `undo_last` 恢复 16——DLL 本身有效，"没有效果"是入口行为设计问题。

**修复**：`HoleEntry.Main` 现在调用新增的 `ShowProbe`，通过 NX 信息窗口（`Session.ListingWindow`，API 已在本机 `NXOpen.xml` 第 637389/637413/666022 行核实）输出「加载成功 + 探查 JSON + 打孔调用提示」，同时保留 LogFile 记录。`ShowProbe` 为 public，便于通过 LiveDebug 反射验证同一条可见输出链路。打孔仍要求显式 `confirm=true`，不会因加载 DLL 而误改模型。

**新构建**（新程序集身份，避免与旧 DLL 冲突）：
`Builds/HolePlugin_DirectLoad/NX.LiveDebug.HolePlugin.directload01.dll`，同目录含 `NX.LiveDebug.Contracts.dll` 与 PDB。直接 `Ctrl+U` 加载这个文件即可看到信息窗口输出；旧 `8ede...` 文件仍可通过 LiveDebug 执行，但直接加载时无可见输出。

**真机复验**（NX PID 21084，ASSA.prt）：

| 步骤 | 结果 |
|---|---|
| `exec ... HoleEntry ShowProbe '{}'` | `success=true`；返回 faceIndex=33 / approxArea=2580 / center=(-21.892,195.866,0)；主线程执行；featureCount 16→16 |
| `exec ... HoleEntry Run '{"mode":"punch","confirm":"true"}'` | `success=true`；featureCount 16→17；3 个 `hole` 埋点；孔位同上 |
| `undo 21084` → `part 21084` | 撤销成功；featureCount=16、bodyCount=1，模型恢复 |

结论：直接加载现在有明确可见反馈；打孔链路在新身份 DLL 上再次真机通过并可完整恢复。
