# 最大面文字曲线插件 —— 开发与真机验收记录

日期：2027-01-01
环境：Siemens NX 12.0.2.9（PID 14080）、Agent `GeomRefs20261220`、dotnet 9.0.304
用途：在最大实体的最大平面上创建 NX 文字特征并生成轮廓曲线，端到端验证「探查 → 可见反馈 → 创建 → 断言 → 撤销恢复」闭环；该插件是上一阶段临时试验的收尾与固化。

## 1. 目标

在当前工作部件最大实体的最大平面上放置一段文字（NX `Text` 特征），并证明：

1. 插件能只读探查最大平面、基线边、面积与文字放置尺寸；
2. 文字特征真实生成，轮廓曲线数量与包围盒可量化，且落在面内；
3. 直接 `Ctrl+U` 加载有可见反馈，创建必须显式确认；
4. 验证后 `undo` 可完整恢复模型。

## 2. 插件实现

项目 `src/NX.LiveDebug.FontCurvePlugin/`（已加入 `NX.LiveDebug.sln`），入口 `NX.LiveDebug.FontCurvePlugin.FontCurveEntry.Run(string)`：

- **`mode=probe`（默认）**：只读。遍历 `Part.Bodies` 取体积最大实体，遍历 `Face` 取 `Planar` 面，在每条面上找最长 `Linear` 边作为文字基线；用面法向构造平面基求出 `u/v` 包围盒（面积优先 `AskMassProps3d`，异常时回退包围盒近似）；用临时 `TextBuilder` 测量字体自然宽高比，按「目标宽 = 最长边 80%、高度上限 = 面短边 35%」计算文字高度与预期宽度。
- **`mode=create + confirm=true`**：在基线边中点向面内偏移 10% 高度处建立坐标系，`SetUndoMark(Visible, "NXLiveDebug_FontCurves")` 后创建 `Text` 特征，返回 `featureTag` / `curveCount` / `bounds` / `insideFace`。
- **原生入口**：`Main` 调用公开的 `ShowProbe`，通过 `Session.ListingWindow` 输出探查 JSON 与创建提示；`GetUnloadOption` 返回 `Immediately`。
- **埋点**：`placement-selected` / `frame-created` / `text-created` / `error` 四个阶段。

### NX 12.0 API 核实（均来自本机 `NXOpen.xml`，未臆造）

| 用途 | API |
|---|---|
| 文字构建器 | `Part.Features.CreateTextBuilder(Feature)` |
| 文字类型 / 文本 / 字体 | `TextBuilder.Type = TextBuilder.Types.Planar`、`TextString`、`SelectFont(string, TextBuilder.ScriptOptions)` |
| 平面框架 | `TextBuilder.PlanarFrame`（`RectangularFrameBuilder`：`CoordinateSystem`、`Height`、`Length`、`WScale`、`AnchorLocation`、`UpdateOnCoordinateSystem()`） |
| 字体脚本集 | `TextBuilder.ScriptOptions.Western` / `Gb2312` 等 |
| 提交 / 销毁 | `Commit()` / `Destroy()` |
| 取轮廓实体 / 包围盒 | `Feature.GetEntities()`、`UFSession.Modl.AskBoundingBox(tag, double[6])` |
| 面/体测量 | `UFSession.Modl.AskMassProps3d`（面面积 `mass[0]` / 体体积 `mass[1]`）、`AskFaceData` |
| 撤销 | `Session.SetUndoMark(MarkVisibility.Visible, name)`、`Session.UndoToLastVisibleMark()` |
| 信息窗口 | `Session.ListingWindow.Open()/WriteLine()/Close()` |

## 3. 验证中发现并修复的问题

1. **默认行为不安全且直接加载无反馈**：原实现 `Main` 直接 `Run("{}")`，默认即创建文字，且无任何界面输出。改为默认 `probe`，创建必须 `confirm=true`；`Main` 走 `ShowProbe` 在 NX 信息窗口显示结果（与 `HolePlugin` 一致）。
2. **撤销标记晚于坐标系创建**：原代码先 `CreateCoordinateSystem` 再 `SetUndoMark`，导致创建失败/撤销时可能遗留坐标系。调整为先设标记再创建 frame；提交失败时在 `catch` 中 `UndoToLastVisibleMark()` 回滚。对象标签差分验证：一次成功创建新增 13 个对象（1 个坐标系 `45/0`、1 个文字特征 `205/0`、11 条轮廓曲线），`undo` 后这 13 个对象全部消失；`Features`/`Curves`/`CoordinateSystems` 集合恢复到基线（24 条原始曲线、1 个原始坐标系）。注：NX 文字特征自身在 `UF CycleAll` 视角可能残留数个内部辅助对象（对象总数非严格等值），但用户可见集合与特征树无残留，文档不将 `objectCount` 作为严格回退断言。
3. **`WScale` 与 `Height` 设置顺序导致文字被压扁**：`PlanarFrame.Length` 在设置 `Height` 后不会自动刷新，必须随后设置一次 `WScale`（100 = 自然宽度）才按新高度重算。原实现先设 `WScale` 再设 `Height`，实测文字 68.97 × 28.20 mm；修复后按自然宽高比定高、最后设 `WScale=100`，实测约 395 × 58.5 mm（预期 376.6 × 57.3），且 `insideFace=true`。
4. **中文字体**：NX 12 的 `TextBuilder.Commit()` 拒绝 `.ttc` 字体集合，传入 `SimSun`、`Microsoft YaHei`、`STSong`、`chinesef` 均报 `NXException: 在系统中找不到指定的字体`（失败后坐标系已回滚，`featureCount` 不变）。单文件 TTF `SimSun-ExtB` 可正常提交，故中文文本默认字体设为 `SimSun-ExtB` 并配 `ScriptOptions.Gb2312`，同时保留 `font` 参数可覆盖。

## 4. 真机验证结果

部件：`E:\Part_Temp\_asm1.prt`（工作部件为装配，基线 `bodyCount=11`、`featureCount=15`、`Curves=24`、`CoordinateSystems=1`）。

| 场景 | 结果 |
|---|---|
| `probe` 默认 | `success=true`，faceTag=46204，faceArea=584925.984，baselineLength=470.796，faceHeight=571.376，textHeight=57.31，plannedWidth=376.636；快照 15/11 不变 |
| `create` 缺少 `confirm` | 返回拒绝错误 `创建文字会修改模型，请显式传 mode=create 且 confirm=true`，模型不变 |
| ASCII 创建（Arial） | `featureCount 15→16`、`bodyCount 11→11`，`curveCount=11`，`insideFace=true`，bounds `[-634.877, 501.796, 66.961]..[-634.877, 560.314, 462.243]`，trace 3 段（placement-selected / frame-created / text-created） |
| ASCII 创建后 `undo` | `featureCount 16→15`、`bodyCount=11`，标签差分确认 13 个新增对象全部移除 |
| 中文创建（SimSun-ExtB，`最大面文字`） | `featureCount 15→16`、`curveCount=22`、`insideFace=true`，bounds `[-634.877, 491.836, 29.278]..[-634.877, 580.728, 499.926]`；`undo` 后回到 15/11 |
| 唯一名构建 | `-p:LiveDebugBuildIdentity=fc04` 生成 `NX.LiveDebug.FontCurvePlugin.fc04.dll`，0 错误（唯一名的默认输出仅因早前从 bin 直接加载被 NX 锁定而有一条 MSB3061 警告，不影响唯一名产物） |

### 冷启动 `run_source` 引用解析验证

在同一 NX 进程首次加载新 Agent 后，第一条 `run_source` 源码直接使用 `NXOpen` / `NXOpen.Features` / `Part.Bodies`，编译执行成功（`FRESH_OK part=_asm1 bodies=11 features=15`）。这验证了 `SourceCompiler` 在 NX 懒加载 `NXOpen` 的情况下，能从 `UGII_BASE_DIR` 与安装目录的 `managed` 目录补齐编译引用的修复。

## 5. 模型保护与残留

- 每次创建前设可见撤销标记；验证后 `undo` 恢复。
- 模板中只对 `featureCount` / `bodyCount` 做断言，配合 `insideFace` 与 `bounds` 复核几何位置。
- 测试部署副本 `Builds/FontCurve_Test/` 属本地运行产物，验证后已清理；需要复验时可用 `-p:LiveDebugBuildIdentity=<id>` 重新构建，或用 `nx_iterate_plugin` 生成唯一名副本。`Builds/*` 被 `.gitignore` 忽略，不入库；源工程与文档入库。
- 验证期间未保存部件；当前（验证结束时）`featureCount=15`、`bodyCount=11`，特征树与曲线集合无测试残留。

## 6. 已知限制

1. 仅支持「最大实体」的「平面且含直线边」的最大面；若最大面不是平面或无直线边会返回明确错误。
2. 在装配工作部件下依赖 `Part.Bodies` 能得到实体（本部件验证通过）；其他装配结构可能需要在组件内运行。
3. 文字依赖 NX 可接受的字体名；`.ttc` 字体集合在本机 NX 12 上无法提交，中文请使用单文件 TTF（本机为 `SimSun-ExtB`）。
4. 文字方向沿最长边方向、锚点 `BottomCenter`，不做自动避让孔槽或面内障碍。
