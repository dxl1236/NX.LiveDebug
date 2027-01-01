# 最大面中心打孔插件 —— 开发与真机验收记录

日期：2026-12-19（2027-01-01 修订：实体平面面筛选 + 面内点求解，见第 8 节）
环境：Siemens NX 12.0.2.9（初版 PID 21084；修订实测 PID 12036）、Agent v8、dotnet 9.0.304
用途：以一个真实建模任务端到端验证 NX.LiveDebug 的「探查 → 编译 → 部署 → 运行 → 断言 → 恢复」闭环。

## 1. 目标

在当前工作部件的最大实体面中心打一个简单孔，并证明：
1. 插件能只读探查并正确识别最大面及其中心；
2. 打孔后生成孔特征，且孔位就是最大面中心；
3. 验证结束后用户模型可完整恢复，不留几何改动。

## 2. 插件实现

新增项目 `src/NX.LiveDebug.HolePlugin/`（加入 `NX.LiveDebug.sln`），入口 `NX.LiveDebug.HolePlugin.HoleEntry.Run(string)`，沿用统一入口约定。

- **mode=probe**（默认）：只读。初版遍历 `Part.Bodies` → `Body.GetFaces()` → `Face.GetEdges()` → `Edge.GetVertices(out Point3d, out Point3d)`，用每条边两端点求面的包围盒，取三个投影面积（XY / YZ / XZ）中的最大者作为该面近似面积；面积最大的面即「最大面」，其包围盒中心作为打孔中心。**2027-01-01 修订**：仅遍历实体体（`Body.IsSolidBody`）的平面面（`SolidFaceType==Planar`），并用 UV 网格采样 + `UF_MODL_ask_uv_points_containment` 求裁剪区内点作为打孔点（包围盒中心可能落在缺口/内孔中），详见第 8 节。
- **mode=punch + confirm=true**：在有效内点打简单孔，直径 / 深度由 context 传入（默认 5.0 / 10.0）。打孔前 `session.SetUndoMark(Visible, "NXLiveDebug_MaxFaceHole")`，验证后可用 `nx_undo_last` 恢复；提交失败时自动 `UndoToLastVisibleMark` 回滚半成品特征。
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

## 8. 2027-01-01 自主迭代修订：实体平面面筛选 + 面内点求解

**背景**：在 `E:\Part_Temp\_asm1.prt`（装配工作部件，11 bodies：10 solid + 1 sheet，15 features）上回归时，旧版选面逻辑选中的最大面是非平面面（`faceType=Offset`），`punch` 报 `NXException: 未选择平的面。`。

**迭代过程**（同一 NX PID 12036 会话内完成，无重启、无手工重载）：

| 轮次 | 变更 | 结果 |
|---|---|---|
| 1 | 只评估 `SolidFaceType==Planar` 的面（唯一名 `holefix01`） | `probe` 选中 `faceIndex=2 / Planar / approxArea=957138.269 / center=(-791.786,885.351,371.540)`；`punch` 仍失败：`NXException: 工具体完全在目标体外。` |
| 2 | 用 `run_source` 实验：先排除片体，再在多个候选点试打并逐次 `UndoToLastVisibleMark` 回滚 | 确认失败原因不是片体/方向，而是该平面面带内孔：包围盒中心 `(-791.786, 371.540)` 落在裁剪区外；同面内点 `(-1032, 625/375/124)` 均打孔成功（featureCount 15→16、bodyCount 11→11）且可回滚 |
| 3 | 实现 UV 网格采样（21×21）+ `UF_MODL_ask_uv_points_containment` 判定面内点（status==1），选靠近面内采样质心且 3×3 邻域均在面内的点，`AskFaceProps` 映射回 3D；提交失败时自动 `UndoToLastVisibleMark`；`probe` 增加 `bboxCenter / insideSamples / sampleCount` 字段（唯一名 `holeit01`） | `probe` 选中 `center=(-791.786,885.351,183.483)`（341/441 采样在面内）；`verify punch` 3/3 断言通过：`featureCount 15→16`、`bodyCount 11→11`、`solidBodyCount 10→10`，`punched=true`；`undo` 后恢复 15 features / 11 bodies / 10 solid |

**验证命令形态**（CLI）：

```text
dotnet build src\NX.LiveDebug.HolePlugin\NX.LiveDebug.HolePlugin.csproj -c Debug -p:LiveDebugBuildIdentity=holeit01
:: 将 bin 下 NX.LiveDebug.HolePlugin.holeit01.dll 复制到 Builds 临时目录（如 Builds/HolePlugin_Iter）后：
NX.LiveDebug.Host.exe exec <pid> <dll> NX.LiveDebug.HolePlugin.HoleEntry Run '{"mode":"probe"}'
NX.LiveDebug.Host.exe verify <pid> <dll> NX.LiveDebug.HolePlugin.HoleEntry Run '{"mode":"punch","confirm":"true"}' '[{"field":"featureCount","op":"delta","expected":1},{"field":"bodyCount","op":"delta","expected":0},{"field":"solidBodyCount","op":"delta","expected":0}]'
NX.LiveDebug.Host.exe undo <pid>
```

**结论**：插件现仅在实体平面面中选面，并在面内找有效打孔点，可在 `_asm1.prt` 上真实打孔并通过断言、可完整撤销；「AI 自主迭代」闭环（同一 NX 会话内 改码 → 唯一名构建 → 临时部署 → 真机执行 → 断言/诊断 → undo）走通。已知限制：UV 网格为固定 21×21，极窄/极小面可能找不到带余量内点而报错；不做钻孔与面边界的精确最小距离计算、不做方向反转（简单孔默认沿放置面向实体内）。
