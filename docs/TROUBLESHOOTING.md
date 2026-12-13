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

## 插件加载失败（第二阶段）
- 确认 `NX.LiveDebug.Contracts.dll` 与插件在同一可探测目录。
- .NET Framework 默认 AppDomain 无法卸载已加载程序集——使用版本化目录（`Build_001`、`Build_002`...），不要覆盖已加载 DLL。

## VS 断点调试（待实现）
- 当前需手动在 Visual Studio 中附加 `ugraf.exe` 进程。
- 确保 DLL 与 PDB 来自同一次构建。`nx_attach_debugger` 自动附加为后续阶段目标。
