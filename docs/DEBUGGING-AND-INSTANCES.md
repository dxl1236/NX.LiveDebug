# 第五阶段：VS 调试附加 + 独立 NX 实例

## Visual Studio 调试附加

`scripts/Attach-VS.ps1`：
- 用 vswhere 定位 Visual Studio（本机：VS 2022，`D:\Program Files\Microsoft Visual Studio\Visual Studio2022\Common7\IDE\devenv.exe`）。
- 列出运行中的 NX 进程及 PID。
- `-TargetPid <pid>`：尝试通过 ROT 中已运行的 VS 实例（DTE COM）自动附加到指定 NX 进程；失败则给出精确手动步骤。
- `-LaunchVs`：无运行中的 VS 时先启动 VS。
- 手动路径：`调试 -> 附加到进程 -> 选择 ugraf.exe (PID)`。

断点调试要点：DLL 与 PDB 必须来自同一次构建（Builds/Build_XXX 与 Builds/Agent 均成对保存）。

## 独立 NX 实例

- Host `launch` 命令：`dotnet NX.LiveDebug.Host.dll launch`，启动一个独立 NX 实例并返回其 PID。
- `scripts/Launch-NX.ps1`：detect → launch → 解析 PID → 提示 Ctrl+U 加载 Agent → `-WaitAgent` 轮询 probe 直到在线。

已验证：launch 成功启动第二个 NX 实例（PID 19260），测试后已关闭，未影响用户原实例（PID 30584）。

关于 Startup 自动加载 Agent：NX 12.0.2 的 Custom Directory 配置文件格式未经实机核实，脚本不臆造该格式，仍采用已验证的 Ctrl+U 首次加载方式。这符合文档 12.2 的"必须实测 Custom Directory 格式"约束。

## 本阶段发现并修复的真实 Bug

1. **PowerShell 中文脚本编码**：无 BOM 的 UTF-8 脚本在 Windows PowerShell 5.1 下被按 GBK 误读，导致中文字符串引号错位、语法解析失败。已把 `Attach-VS.ps1`/`Launch-NX.ps1` 转为 UTF-8 with BOM，语法校验通过。
2. **只读变量 `$Pid` 冲突**：PowerShell 的 `$Pid` 是当前进程 ID 的自动只读变量，不能用作脚本参数名（报"无法覆盖变量 Pid"）。已改为 `$TargetPid`。
3. **launch 子进程句柄继承**：`Process.Start(UseShellExecute=false)` 会让 NX 继承父进程 stdout/stderr 句柄，可能使调用方一直等不到 EOF。已在 `NxProcessManager.Launch` 中重定向并异步 draining 子进程输出。（说明：实测 `| head` 管道的 SIGTERM 主要是 head 提前关闭管道所致，直接重定向到文件 launch 退出码为 0；句柄修复仍是正确加固。）

## 验证结果

| 项 | 结论 | 证据 |
|---|---|---|
| 三脚本语法校验 | ✅ | Parser.ParseFile 全部 0 错误 |
| Attach-VS 实跑 | ✅ | 列出 PID 30584，定位 VS2022 路径，输出手动步骤 |
| launch 启动独立实例 | ✅ | 新 PID 19260，已关闭 |
| 全解决方案编译 | ✅ | 0 警告 0 错误 |
