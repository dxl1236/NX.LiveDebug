# 架构说明

## 三大部分

```
Codex / 人工
    |  CLI（第四阶段改为 MCP）
NX.LiveDebug.Host  (net8.0-windows)
    |  Named Pipe 客户端 + JSON
    |  环境识别 / 进程管理 / 编译部署（后两项目前部分实现）
    v  Named Pipe: NX.LiveDebug.<pid>
真实 NX 12.0.2 进程
    |
NX.LiveDebug.Agent  (net462, C#6.0, 常驻)
    |  Pipe 接收线程 -> JSON 解析 -> NX UI 主线程调度 -> NX API
    v
NXOpen API / 测试插件
```

## 关键设计决策

### 线程安全（最重要）
Named Pipe 接收线程**绝不**直接调用 NX API。所有触及 NX 的命令由 `NxCommandHandler` 经 `NxMainThreadDispatcher.Invoke<T>` 同步投递到 NX UI 主线程。调度基于 WinForms `Control.Invoke`/`BeginInvoke`，其在 NX 中的可靠性标记为**待实机验证**——禁止在没有验证前视其为 NX 官方保证的主线程接口。

### 通信协议
- 传输：Windows Named Pipe，字节流，一行一条 JSON。
- 管道名：`NX.LiveDebug.<pid>`（按 PID 隔离，支持多 NX 实例）。
- 序列化：Agent 用 `DataContractJsonSerializer`，Host 用 `System.Text.Json`；两者通过 camelCase 命名保持互通（已验证 13/13）。
- 命令：`probe` / `get_status` / `get_part_state` / `get_logs` / `get_exception` / `shutdown_agent`；`load_and_run` 为第二阶段预留。
- 兼容：保留纯文本 `PING` → `PONG|<pid>` 探针。

### 环境识别
`NxInstallFinder` 多位置检索注册表（HKLM/HKCU、Siemens/Unigraphics、WOW6432Node、Uninstall）与环境变量（UGII_BASE_DIR/ROOT_DIR），候选统一经文件验证（ugraf.exe + NXOpen.dll），版本优先 NX12.0.x。不把任何单一键视为固定标准。

### DLL 版本隔离（第二/三阶段）
.NET Framework 默认 AppDomain 无法单独卸载 `Assembly.LoadFrom` 的程序集，因此测试插件按 `Builds/Build_001`、`Build_002`... 版本化目录部署，避免覆盖已加载 DLL。

## 已于第二阶段实现
- 插件编译（`build`）/ 版本化部署（`deploy`，Build_XXX 隔离目录）。
- `load_and_run`：`Assembly.LoadFrom` + 显式入口定位 + 签名校验 + `AssemblyResolve` 依赖解析 + 主线程反射调用。
- 执行前后模型快照对比与完整异常堆栈（含 `TargetInvocationException.InnerException`）。

## 尚未实现（后续阶段）
- MCP STDIO Server 与 Codex 配置（第四阶段）。
- 测试断言引擎（第三阶段，快照结构已就绪，断言逻辑待实现）。
- VS 调试器自动附加（第五阶段）。
