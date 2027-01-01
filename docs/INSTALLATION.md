# 安装与首次部署

> 当前验证状态与已知限制见 [STATUS.md](STATUS.md)。

## 环境要求
- Siemens NX 12.0.2（本机：`E:\Program Files\Siemens\NX 12.0`，版本 12.0.2.9）。
- .NET SDK（本机 6.0 / 9.0 均可构建；Host 目标 net8.0-windows 由 SDK 9.0 支持）。
- Windows 平台（Named Pipe、注册表、Windows Forms 依赖）。

## 构建
```bash
cd NX.LiveDebug
dotnet build NX.LiveDebug.sln
```

> **DLL 锁注意**：若 NX 已经加载过 `src\...\bin` 下的默认名 DLL，该文件会被 NX 占用，默认构建会在复制阶段报 `MSB3027`。
> 测试请只加载 `Builds\` 下的部署副本；需要重编整个解决方案时用唯一身份：
> `dotnet build NX.LiveDebug.sln -p:LiveDebugBuildIdentity=<id>`
> （不要传 `-p:AssemblyName`，会污染 `ProjectReference`）。

## 部署 Agent
```powershell
.\scripts\Install-Agent.ps1
```
将以下文件放在同一目录（默认 `Builds/Agent`）：
- `NX.LiveDebug.Agent.dll`（可由 `LiveDebugBuildIdentity` 生成唯一名，如 `NX.LiveDebug.Agent.v8.dll`）
- `NX.LiveDebug.Agent.pdb`
- `NX.LiveDebug.Contracts.dll`（Agent 依赖，必须同目录；**必须是 net462 版本**，取 `src/NX.LiveDebug.Contracts/bin/Debug/net462/`，不要取 `netstandard2.0/`）
- `NX.LiveDebug.Contracts.pdb`

## 首次加载 Agent
当前 NX 已运行时，Host 无法远程注入托管程序集。首次需人工：
1. 打开 NX 12.0.2。
2. `Ctrl+U` → 选择 `Builds/Agent/NX.LiveDebug.Agent.dll`（部署副本；**不要选 `src\...\bin` 下的文件**，避免锁住构建输出）。
3. Agent 创建管道 `NX.LiveDebug.<pid>`，日志写入 `%TEMP%\NX.LiveDebug.Agent.log`。

## 自动加载 Agent（NX 启动时）

机制（依据 NX Open Programmer's Guide「Automatically at NX Start up」/「Application Directory Structure」）：

- NX 启动时会扫描 `startup` 目录下的库并立即调用标准入口。**C/C++** 入口是 `ufsta`，**.NET 程序集**入口是 `public static int Startup()`（返回 `int` 或 `string`；返回 `void` 会被拒绝）。
- `startup` 目录位于 NX 的应用根目录下：把根目录设为环境变量 `UGII_USER_DIR=<root>`（注意**不包含** `startup` 本身），或把 `<root>` 写进 `UGII_CUSTOM_DIRECTORY_FILE` 指向的 `custom_dirs.dat`（默认 `%UGII_ROOT_DIR%\menus\custom_dirs.dat`）。
- 启动入口应只调用 Session 对象方法（注册回调/对话框等），不要做部件/几何操作；启动早期 NX 尚未完全初始化。
- 注册了回调的程序必须用 `GetUnloadOption` 返回 `AtTermination`；本 Agent 已满足。

本项目的实现：

- `src/NX.LiveDebug.Agent/AgentEntry.cs` 已增加 `public static int Startup()`，内部调用 `Main(new string[0])`，仅初始化主线程调度器并启动 Named Pipe 服务，不触碰任何部件几何；模型读写请求仍由管道到达后经主线程调度执行。
- 该改动已编译通过（唯一身份示例 `NX.LiveDebug.Agent.startup01.dll`，0 错误 0 警告）。
- 本机部署样例：`Builds\StartupAutoLoad\startup\`（含 `NX.LiveDebug.Agent.startup01.dll` 与 net462 `NX.LiveDebug.Contracts.dll`，该目录被 `.gitignore` 忽略，不入库）。

启用与验证步骤：

1. 建一个应用根目录，例如 `E:\Git\source\NXLiveDebug\Builds\StartupAutoLoad`，其下建 `startup\` 子目录，把 Agent DLL 与 `NX.LiveDebug.Contracts.dll` 放进 `startup\`。
2. 设置用户环境变量 `UGII_USER_DIR=E:\Git\source\NXLiveDebug\Builds\StartupAutoLoad`（或把该根目录加入 `custom_dirs.dat`），重启 NX。
3. 检查管道 `\\.\pipe\NX.LiveDebug.<新 PID>` 是否出现，以及 `%TEMP%\NX.LiveDebug.Agent.log` 是否有 `NX.LiveDebug.Agent started. Pipe=NX.LiveDebug.<PID> ...`。
4. 运行 `.\scripts\Smoke-Test.ps1` 做全链路自检。

> **实测状态**：入口代码与部署包已就绪，但**尚未在独立 NX 实例完成启动自动加载实测**（需启动/重启 NX 验证，见 [STATUS.md](STATUS.md)）。实测前请继续使用 `Ctrl+U` 加载；若启动自动加载成功，未来可省去手动步骤。
>
> 备注：`startup\` 目录中的 `NX.LiveDebug.Contracts.dll` 没有启动入口，NX 扫描时可能记录一条找不到入口点的日志提示；是否影响加载以实测为准。另一个候选是环境变量 `USER_STARTUP=<DLL 完整路径>`（启动更晚、适合需要部件操作的场景），但 .NET 程序集在该入口下的兼容性在社区资料中存在分歧，优先使用 `startup` 目录方式。

## NX 卸载选项
`AgentEntry.GetUnloadOption` 返回 `Session.LibraryUnloadOption.AtTermination`（本机 NXOpen.xml 已核实该枚举值存在），请求 NX 在进程终止时卸载。

## 验证
```bash
dotnet run --project src/NX.LiveDebug.Host -- detect
dotnet run --project src/NX.LiveDebug.Host -- list
dotnet run --project src/NX.LiveDebug.Host -- ping <pid>
dotnet run --project src/NX.LiveDebug.Host -- status <pid>
```

一键真机自检（推荐，自动发现唯一在线 NX）：

```powershell
.\scripts\Smoke-Test.ps1
```

其他排错见 [TROUBLESHOOTING.md](TROUBLESHOOTING.md)。
