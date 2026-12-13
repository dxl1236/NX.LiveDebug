using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using NX.LiveDebug.Contracts;

namespace NX.LiveDebug.Host
{
    /// <summary>
    /// 工具定义：name/description/inputSchema（JSON Schema 字符串）+ 执行委托。
    /// </summary>
    public class ToolDefinition
    {
        public string Name { get; set; }
        public string Description { get; set; }
        public string InputSchema { get; set; }
        public Func<JsonObjectLike, ToolOutcome> Handler { get; set; }

        public ToolOutcome Execute(JsonObjectLike args)
        {
            return Handler(args);
        }
    }

    /// <summary>
    /// 轻量参数视图，屏蔽 System.Text.Json.Nodes 细节，便于读取工具参数。
    /// </summary>
    public class JsonObjectLike
    {
        private static readonly JsonSerializerOptions AssertionJsonOptions =
            new JsonSerializerOptions
            {
                PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
                PropertyNameCaseInsensitive = true
            };

        private readonly System.Text.Json.Nodes.JsonObject _obj;
        public JsonObjectLike(System.Text.Json.Nodes.JsonObject obj) { _obj = obj; }

        public string Str(string key, string defaultValue = null)
        {
            System.Text.Json.Nodes.JsonNode node;
            if (_obj != null && _obj.TryGetPropertyValue(key, out node) && node != null)
            {
                try { return node.GetValue<string>(); }
                catch { return node.ToJsonString().Trim('"'); }
            }
            return defaultValue;
        }

        public int Int(string key, int defaultValue)
        {
            string s = Str(key, null);
            int v;
            return int.TryParse(s, out v) ? v : defaultValue;
        }

        /// <summary>读取断言规则数组（JSON 字符串形式或 JSON 数组）。解析失败时抛出异常以免静默跳过断言。</summary>
        public List<AssertionRule> Assertions(string key)
        {
            System.Text.Json.Nodes.JsonNode node;
            if (_obj == null || !_obj.TryGetPropertyValue(key, out node) || node == null)
                return new List<AssertionRule>();

            string rawJson;
            if (node is System.Text.Json.Nodes.JsonArray)
            {
                rawJson = node.ToJsonString();
            }
            else
            {
                rawJson = Str(key, null);
                if (string.IsNullOrWhiteSpace(rawJson))
                    return new List<AssertionRule>();
            }

            try
            {
                var rules = JsonSerializer.Deserialize<List<AssertionRule>>(rawJson, AssertionJsonOptions);
                return rules ?? new List<AssertionRule>();
            }
            catch (Exception ex)
            {
                throw new ArgumentException("assertions JSON 解析失败: " + ex.Message, ex);
            }
        }
    }

    public static class ToolCatalog
    {
        private static readonly JsonSerializerOptions PrintOptions =
            new JsonSerializerOptions
            {
                WriteIndented = true,
                PropertyNamingPolicy = JsonNamingPolicy.CamelCase
            };

        private static readonly JsonSerializerOptions ParseOptions =
            new JsonSerializerOptions
            {
                PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
                PropertyNameCaseInsensitive = true
            };

        private static readonly List<ToolDefinition> _tools = BuildTools();
        public static IReadOnlyList<ToolDefinition> All { get { return _tools; } }

        public static ToolDefinition Find(string name)
        {
            return _tools.FirstOrDefault(
                t => string.Equals(t.Name, name, StringComparison.OrdinalIgnoreCase));
        }

        private static string Schema(string properties, string required = "")
        {
            string req = string.IsNullOrEmpty(required)
                ? string.Empty
                : ",\"required\":" + required;
            return "{\"type\":\"object\",\"properties\":" + properties + req + "}";
        }

        private static ToolOutcome Ok(object value)
        {
            string text = value is string
                ? (string)value
                : JsonSerializer.Serialize(value, PrintOptions);
            return new ToolOutcome { Text = text, IsError = false };
        }

        private static ToolOutcome Fail(string message)
        {
            return new ToolOutcome { Text = message, IsError = true };
        }

        private static List<ToolDefinition> BuildTools()
        {
            var list = new List<ToolDefinition>();

            // 1. nx_detect_installations
            list.Add(new ToolDefinition
            {
                Name = "nx_detect_installations",
                Description = "识别本机 Siemens NX 安装（注册表多位置 + 环境变量 + 文件验证）。无需参数。",
                InputSchema = Schema("{}"),
                Handler = a =>
                {
                    var installs = NxInstallFinder.DetectAll();
                    return Ok(installs);
                }
            });

            // 2. nx_get_status —— 进程与 Agent 在线状态
            list.Add(new ToolDefinition
            {
                Name = "nx_get_status",
                Description = "列出运行中的 NX 进程及其 Agent 管道名。无需参数。",
                InputSchema = Schema("{}"),
                Handler = a => Ok(NxProcessManager.FindRunning())
            });

            // 3. nx_launch_instance
            list.Add(new ToolDefinition
            {
                Name = "nx_launch_instance",
                Description = "启动一个独立 NX 实例（使用检测到的最佳安装）。无需参数。",
                InputSchema = Schema("{}"),
                Handler = a =>
                {
                    var install = NxInstallFinder.DetectBest();
                    if (install == null)
                        return Fail("未检测到有效 NX 安装，无法启动。");
                    return Ok(NxProcessManager.Launch(install));
                }
            });

            // 4. 通用 Agent 命令工具：probe/status/part/logs/exception/undo
            list.Add(AgentTool(
                "nx_probe",
                "检查指定 NX 进程的 Agent 是否在线。",
                Schema("{\"pid\":{\"type\":\"integer\",\"description\":\"NX 进程 PID\"}}", "[\"pid\"]"),
                "probe"));

            list.Add(AgentTool(
                "nx_get_model_state",
                "获取 NX 状态：版本、工作部件、Body/Feature 计数。",
                Schema("{\"pid\":{\"type\":\"integer\",\"description\":\"NX 进程 PID\"}}", "[\"pid\"]"),
                "get_status"));

            list.Add(AgentTool(
                "nx_get_part_snapshot",
                "获取当前工作部件的模型快照。",
                Schema("{\"pid\":{\"type\":\"integer\",\"description\":\"NX 进程 PID\"}}", "[\"pid\"]"),
                "get_part_state"));

            list.Add(AgentTool(
                "nx_get_logs",
                "获取 Agent 日志尾部。",
                Schema("{\"pid\":{\"type\":\"integer\",\"description\":\"NX 进程 PID\"}}", "[\"pid\"]"),
                "get_logs"));

            list.Add(AgentTool(
                "nx_get_last_exception",
                "获取 Agent 最近一次异常。",
                Schema("{\"pid\":{\"type\":\"integer\",\"description\":\"NX 进程 PID\"}}", "[\"pid\"]"),
                "get_exception"));

            list.Add(AgentTool(
                "nx_undo_last",
                "撤销到最近可见标记，用于测试后恢复用户模型。",
                Schema("{\"pid\":{\"type\":\"integer\",\"description\":\"NX 进程 PID\"}}", "[\"pid\"]"),
                "undo_last"));

            // 5. nx_build_project
            list.Add(new ToolDefinition
            {
                Name = "nx_build_project",
                Description = "编译 NX 插件项目；可选择传入唯一构建身份，避免 NX 同一会话复用旧版同名程序集。",
                InputSchema = Schema(
                    "{\"projectPath\":{\"type\":\"string\",\"description\":\"项目 .csproj 路径或项目目录\"}," +
                    "\"configuration\":{\"type\":\"string\",\"description\":\"Debug 或 Release，默认 Debug\"}," +
                    "\"uniqueAssemblyIdentity\":{\"type\":\"boolean\",\"description\":\"传入 LiveDebugBuildIdentity 属性供项目生成唯一 AssemblyName\"}}",
                    "[\"projectPath\"]"),
                Handler = a =>
                {
                    string project = a.Str("projectPath");
                    if (string.IsNullOrEmpty(project) || (!File.Exists(project) && !Directory.Exists(project)))
                        return Fail("项目文件或目录不存在: " + project);
                    string config = a.Str("configuration", "Debug");
                    bool uniqueAssemblyIdentity = string.Equals(
                        a.Str("uniqueAssemblyIdentity", "false"), "true", StringComparison.OrdinalIgnoreCase);
                    var result = BuildManager.Build(project, config, 180000, uniqueAssemblyIdentity);
                    return new ToolOutcome
                    {
                        Text = "exitCode=" + result.ExitCode + "\n" + result.Output,
                        IsError = !result.Success
                    };
                }
            });

            // 6. nx_deploy_plugin
            list.Add(new ToolDefinition
            {
                Name = "nx_deploy_plugin",
                Description = "把插件输出目录版本化部署到 Builds 下的新目录。",
                InputSchema = Schema(
                    "{\"sourceDirectory\":{\"type\":\"string\",\"description\":\"插件 bin 输出目录\"}," +
                    "\"buildsRoot\":{\"type\":\"string\",\"description\":\"Builds 根目录（可选，默认读取 NXLIVEDEBUG_BUILDS 或自动定位仓库 Builds 目录）\"}}",
                    "[\"sourceDirectory\"]"),
                Handler = a =>
                {
                    string source = a.Str("sourceDirectory");
                    string root = a.Str("buildsRoot");
                    var result = DeployManager.Deploy(source, root);
                    return new ToolOutcome
                    {
                        Text = JsonSerializer.Serialize(result, PrintOptions),
                        IsError = !result.Success
                    };
                }
            });

            // 7. nx_run_plugin —— 加载并运行插件
            list.Add(RunPluginTool(false));

            // 8. nx_verify_plugin —— 运行插件 + 前后快照断言
            list.Add(RunPluginTool(true));

            return list;
        }

        private static ToolDefinition AgentTool(
            string name, string description, string schema, string command)
        {
            return new ToolDefinition
            {
                Name = name,
                Description = description,
                InputSchema = schema,
                Handler = a =>
                {
                    int pid = a.Int("pid", 0);
                    if (pid <= 0)
                        return Fail("缺少有效 pid。");
                    return SendAgent(pid, command, null, 15000);
                }
            };
        }

        private static ToolDefinition RunPluginTool(bool withAssertions)
        {
            string name = withAssertions ? "nx_verify_plugin" : "nx_run_plugin";
            string desc = withAssertions
                ? "运行插件并对前后模型快照应用断言规则，返回响应与断言报告。"
                : "在 NX 进程内加载程序集并反射调用测试入口。";

            string props =
                "\"pid\":{\"type\":\"integer\",\"description\":\"NX 进程 PID\"}," +
                "\"assemblyPath\":{\"type\":\"string\",\"description\":\"插件 DLL 绝对路径\"}," +
                "\"typeName\":{\"type\":\"string\",\"description\":\"类型全名，默认 NX.LiveDebug.SamplePlugin.PluginEntry\"}," +
                "\"methodName\":{\"type\":\"string\",\"description\":\"方法名，默认 Run\"}," +
                "\"context\":{\"type\":\"string\",\"description\":\"传给插件的 JSON 上下文字符串，默认 {}\"}";
            if (withAssertions)
                props += "," +
                    "\"assertions\":{\"type\":\"string\",\"description\":\"断言规则 JSON 数组字符串。字段 field/op/expected。示例: [{\\\"field\\\":\\\"featureCount\\\",\\\"op\\\":\\\"delta\\\",\\\"expected\\\":1}]\"}";

            return new ToolDefinition
            {
                Name = name,
                Description = desc,
                InputSchema = Schema("{" + props + "}", "[\"pid\",\"assemblyPath\"]"),
                Handler = a =>
                {
                    int pid = a.Int("pid", 0);
                    string dll = a.Str("assemblyPath");
                    if (pid <= 0)
                        return Fail("缺少有效 pid。");
                    if (string.IsNullOrEmpty(dll))
                        return Fail("缺少 assemblyPath。");
                    if (!File.Exists(dll))
                        return Fail("插件 DLL 不存在: " + dll);

                    string typeName = a.Str("typeName", "NX.LiveDebug.SamplePlugin.PluginEntry");
                    string methodName = a.Str("methodName", "Run");
                    string context = a.Str("context", "{}");

                    List<AssertionRule> rules = null;
                    if (withAssertions)
                    {
                        try
                        {
                            rules = a.Assertions("assertions");
                        }
                        catch (ArgumentException ex)
                        {
                            return Fail(ex.Message);
                        }
                    }

                    var payload = new NxRequestPayload
                    {
                        AssemblyPath = dll,
                        TypeName = typeName,
                        MethodName = methodName,
                        Context = context
                    };
                    ToolOutcome outcome = SendAgent(
                        pid,
                        "load_and_run",
                        payload,
                        PipeClient.ResolveExecTimeoutMs());
                    if (!withAssertions || outcome.IsError)
                        return outcome;

                    NxResponse response = ParseResponse(outcome.Text);
                    if (response == null)
                        return outcome;

                    AssertionReport report = AssertionEngine.Evaluate(
                        response.Data == null ? null : response.Data.BeforeSnapshot,
                        response.Data == null ? null : response.Data.AfterSnapshot,
                        rules);
                    var combined = new { response = response, assertion = report };
                    return new ToolOutcome
                    {
                        Text = JsonSerializer.Serialize(combined, PrintOptions),
                        IsError = !report.Passed
                    };
                }
            };
        }

        private static ToolOutcome SendAgent(
            int pid,
            string command,
            NxRequestPayload payload,
            int readTimeoutMs)
        {
            var client = new PipeClient("NX.LiveDebug." + pid, 10000, readTimeoutMs);
            var request = new NxRequest
            {
                RequestId = Guid.NewGuid().ToString("N"),
                Command = command,
                Payload = payload ?? new NxRequestPayload()
            };
            NxResponse response = client.Send(request);
            return new ToolOutcome
            {
                Text = JsonSerializer.Serialize(response, PrintOptions),
                IsError = !response.Success
            };
        }

        private static NxResponse ParseResponse(string text)
        {
            try
            {
                return JsonSerializer.Deserialize<NxResponse>(text, ParseOptions);
            }
            catch
            {
                return null;
            }
        }
    }
}
