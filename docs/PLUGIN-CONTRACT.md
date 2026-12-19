# 插件契约（第二阶段）

> 本文件定义 `load_and_run` 命令的插件入口与通信契约。该命令已在第二阶段实现并经真机验证通过（详见 [LIVE-VERIFICATION.md](LIVE-VERIFICATION.md) 第三、四节）；下文中的"正式实现应使用统一结果对象"为插件编写建议，示例中的手工 JSON 拼接仅用于说明最小入口形态。

## 统一测试入口

每个自动化测试插件实现：

```csharp
public static class PluginEntry
{
    public static string Run(string jsonContext)
    {
        // 执行真实 NX 功能
        return "{\"success\":true}";
    }
}
```

正式实现应使用统一结果对象与 JSON 序列化器，不手工拼接 JSON。

## load_and_run 请求

```json
{
  "requestId": "10002",
  "command": "load_and_run",
  "payload": {
    "assemblyPath": "D:\\NXDebug\\Build_001\\TestPlugin.dll",
    "typeName": "TestPlugin.PluginEntry",
    "methodName": "Run",
    "context": "{}"
  }
}
```

Agent 执行步骤：
1. 检查 DLL 存在且可读。
2. `Assembly.LoadFrom(assemblyPath)`。
3. 定位指定类型与静态方法，校验签名。
4. 在 NX UI 主线程执行。
5. 捕获异常（含 `TargetInvocationException.InnerException`）。
6. 返回结构化结果。

不做自动类型扫描，入口必须由请求显式指定，避免误调用。

## 两种入口共存
- 自动化测试：`public static string Run(string jsonContext)`，供 Agent 反射调用。
- NX 标准插件：`public static void Main(string[] args)`，供 NX 原生机制调用。打孔插件的 `Main` 只做只读探查，并通过 `Session.ListingWindow` 在 NX 信息窗口显示结果（见 `HOLE-PLUGIN-VERIFICATION.md` 第 7 节）；模型修改必须由 `Run` + 显式 `confirm=true` 触发，不因加载 DLL 而发生。

反射调用 `Main` 不等于完整模拟 NX Ctrl+U 的执行流程；依赖原生启动行为的插件需单独验证。
