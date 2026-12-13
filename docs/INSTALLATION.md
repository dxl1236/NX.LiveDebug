# 安装与首次部署

## 环境要求
- Siemens NX 12.0.2（本机：`E:\Program Files\Siemens\NX 12.0`，版本 12.0.2.9）。
- .NET SDK（本机 6.0 / 9.0 均可构建；Host 目标 net8.0-windows 由 SDK 9.0 支持）。
- Windows 平台（Named Pipe、注册表、Windows Forms 依赖）。

## 构建
```bash
cd NX.LiveDebug
dotnet build NX.LiveDebug.sln
```

## 部署 Agent
将以下文件放在同一目录（默认 `Builds/Agent`）：
- `NX.LiveDebug.Agent.dll`
- `NX.LiveDebug.Agent.pdb`
- `NX.LiveDebug.Contracts.dll`（Agent 依赖，必须同目录）
- `NX.LiveDebug.Contracts.pdb`

## 首次加载 Agent
当前 NX 已运行时，Host 无法远程注入托管程序集。首次需人工：
1. 打开 NX 12.0.2。
2. `Ctrl+U` → 选择 `Builds/Agent/NX.LiveDebug.Agent.dll`。
3. Agent 创建管道 `NX.LiveDebug.<pid>`，日志写入 `%TEMP%\NX.LiveDebug.Agent.log`。

替代方案（待实机验证）：通过 NX Custom Directory 的 `startup` 目录在 NX 启动时自动加载。入口签名、加载行为需在 NX12.0.2 实测。

## NX 卸载选项
`AgentEntry.GetUnloadOption` 返回 `Session.LibraryUnloadOption.AtTermination`（本机 NXOpen.xml 已核实该枚举值存在），请求 NX 在进程终止时卸载。

## 验证
```bash
dotnet run --project src/NX.LiveDebug.Host -- detect
dotnet run --project src/NX.LiveDebug.Host -- list
dotnet run --project src/NX.LiveDebug.Host -- ping <pid>
dotnet run --project src/NX.LiveDebug.Host -- status <pid>
```
