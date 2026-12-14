using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using NX.LiveDebug.Contracts;

namespace NX.LiveDebug.Host
{
    internal class Program
    {
        private static readonly JsonSerializerOptions JsonOptions =
            new JsonSerializerOptions
            {
                PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
                WriteIndented = true
            };

        private static readonly JsonSerializerOptions ReadJsonOptions =
            new JsonSerializerOptions
            {
                PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
                PropertyNameCaseInsensitive = true
            };

        private static int Main(string[] args)
        {
            if (args.Length < 1)
            {
                PrintUsage();
                return 1;
            }

            string command = args[0].ToLowerInvariant();

            // MCP STDIO 模式：stdout 专用于 JSON-RPC 帧，禁止任何普通输出。
            if (command == "--mcp" || command == "mcp")
                return McpServer.Run();

            try
            {
                switch (command)
                {
                    case "detect":
                        return CmdDetect();
                    case "list":
                        return CmdList();
                    case "launch":
                        return CmdLaunch();
                    case "probe":
                    case "status":
                    case "part":
                    case "logs":
                    case "exception":
                    case "shutdown":
                    case "undo":
                    case "cancel":
                    case "runtime":
                        return CmdAgentCommand(command, args);
                    case "ping":
                        return CmdPing(args);
                    case "exec":
                        return CmdExec(args);
                    case "run-source":
                        return CmdRunSource(args);
                    case "verify":
                        return CmdVerify(args);
                    case "build":
                        return CmdBuild(args);
                    case "deploy":
                        return CmdDeploy(args);
                    case "--help":
                    case "-h":
                        PrintUsage();
                        return 0;
                    default:
                        // 兼容旧入口：单个 PID 参数执行 PING 自检。
                        int pid;
                        if (int.TryParse(args[0], out pid))
                            return CmdPingPid(pid);

                        Console.WriteLine("未知命令: " + args[0]);
                        PrintUsage();
                        return 1;
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine("错误: " + ex.Message);
                return 4;
            }
        }

        private static int CmdDetect()
        {
            List<NxInstallInfo> installs = NxInstallFinder.DetectAll();

            Console.WriteLine("检测到的 NX 安装候选: " + installs.Count);
            foreach (NxInstallInfo info in installs)
            {
                Console.WriteLine(JsonSerializer.Serialize(info, JsonOptions));
            }

            if (installs.Count == 0)
            {
                Console.WriteLine("未检测到有效 NX 安装。");
                return 3;
            }
            return 0;
        }

        private static int CmdList()
        {
            List<NxProcessInfo> processes = NxProcessManager.FindRunning();

            Console.WriteLine("运行中的 NX 进程: " + processes.Count);
            foreach (NxProcessInfo info in processes)
            {
                Console.WriteLine(JsonSerializer.Serialize(info, JsonOptions));
            }
            return 0;
        }

        private static int CmdLaunch()
        {
            NxInstallInfo install = NxInstallFinder.DetectBest();
            if (install == null)
            {
                Console.WriteLine("未检测到有效 NX 安装，无法启动。");
                return 3;
            }

            Console.WriteLine("启动 NX: " + install.UgrafPath);
            NxProcessInfo process = NxProcessManager.Launch(install);
            Console.WriteLine(JsonSerializer.Serialize(process, JsonOptions));
            return 0;
        }

        private static int CmdAgentCommand(string command, string[] args)
        {
            int pid = ParsePid(args);
            if (pid <= 0)
                return 1;

            string pipeName = "NX.LiveDebug." + pid;
            PipeClient client = new PipeClient(pipeName, 10000, 15000);

            // Host 使用简短命令名，Agent 使用 get_ 前缀命令名；此处做统一映射。
            string mapped;
            switch (command)
            {
                case "status":    mapped = "get_status";     break;
                case "part":      mapped = "get_part_state"; break;
                case "logs":      mapped = "get_logs";       break;
                case "exception": mapped = "get_exception";  break;
                case "shutdown":  mapped = "shutdown_agent"; break;
                case "undo":      mapped = "undo_last";      break;
                case "runtime":   mapped = "get_runtime_status"; break;
                default:          mapped = command;          break;
            }

            NxRequest request = new NxRequest
            {
                RequestId = Guid.NewGuid().ToString("N"),
                Command = mapped,
                Payload = new NxRequestPayload()
            };

            NxResponse response = client.Send(request);

            Console.WriteLine(JsonSerializer.Serialize(response, JsonOptions));

            if (!response.Success)
            {
                if (response.Error != null)
                    Console.Error.WriteLine(
                        "Agent 错误: " + response.Error.Type +
                        " | " + response.Error.Message);
                return 2;
            }
            return 0;
        }

        private static int CmdBuild(string[] args)
        {
            // build <项目路径> [Debug|Release]
            if (args.Length < 2)
            {
                Console.WriteLine(
                    "用法: build <项目路径或目录> [Debug|Release]");
                return 1;
            }

            string project = args[1];
            string config = args.Length > 2 ? args[2] : "Debug";

            BuildManager.BuildResult result =
                BuildManager.Build(project, config);

            Console.WriteLine("编译" +
                (result.Success ? "成功" : "失败") +
                "（退出码 " + result.ExitCode + "）: " + project);

            string[] lines = result.Output.Split(
                new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
            foreach (string line in lines)
                Console.WriteLine("  " + line);

            return result.Success ? 0 : 2;
        }

        private static int CmdDeploy(string[] args)
        {
            // deploy <源目录> [Builds根目录]
            if (args.Length < 2)
            {
                Console.WriteLine(
                    "用法: deploy <源目录> [Builds根目录]");
                return 1;
            }

            string source = args[1];
            string root = args.Length > 2 ? args[2] : null;

            DeployManager.DeployResult result =
                DeployManager.Deploy(source, root);

            Console.WriteLine(result.Message);
            Console.WriteLine(JsonSerializer.Serialize(result, JsonOptions));
            return result.Success ? 0 : 2;
        }

        /// <summary>
        /// verify = exec + 前后快照断言。
        /// verify &lt;pid&gt; &lt;dll&gt; [type] [method] [context] &lt;assertionsJson&gt;
        /// assertionsJson 为断言规则数组，如
        /// [{"field":"featureCount","op":"delta","expected":1}]
        /// </summary>
        private static int CmdVerify(string[] args)
        {
            // verify <pid> <dll> [type] [method] [context] <assertions-json>
            // 断言 JSON 固定为最后一个参数。
            if (args.Length < 4)
            {
                Console.WriteLine(
                    "用法: verify <pid> <assemblyPath> [typeName] [methodName] [context] <assertionsJson>");
                return 1;
            }

            int pid = ParsePidFrom(args[1]);
            if (pid <= 0)
                return 1;

            string assertionsJson = args[args.Length - 1];

            // 先解析断言规则，避免语法错误时仍去执行插件修改模型。
            List<AssertionRule> rules;
            try
            {
                rules = string.IsNullOrWhiteSpace(assertionsJson)
                    ? new List<AssertionRule>()
                    : JsonSerializer.Deserialize<List<AssertionRule>>(
                        assertionsJson, ReadJsonOptions);
            }
            catch (Exception ex)
            {
                Console.WriteLine("断言规则解析失败: " + ex.Message);
                return 3;
            }

            // 参数布局：type/method/context 为可选，断言在末尾。
            // 依据总参数个数映射：
            //   6 => pid dll type method context assertions
            //   5 => pid dll type method assertions (context 默认 {})
            //   4 => pid dll type assertions       (method/context 默认)
            string typeName = "NX.LiveDebug.SamplePlugin.PluginEntry";
            string methodName = "Run";
            string context = "{}";

            if (args.Length >= 6)
            {
                typeName = args[3];
                methodName = args[4];
                context = args[5];
            }
            else if (args.Length == 5)
            {
                typeName = args[3];
                methodName = args[4];
            }
            else if (args.Length == 4)
            {
                typeName = args[3];
            }

            NxRequest request = new NxRequest
            {
                RequestId = Guid.NewGuid().ToString("N"),
                Command = "load_and_run",
                Payload = new NxRequestPayload
                {
                    AssemblyPath = args[2],
                    TypeName = typeName,
                    MethodName = methodName,
                    Context = context
                }
            };

            PipeClient client = new PipeClient(
                "NX.LiveDebug." + pid,
                10000,
                PipeClient.ResolveExecTimeoutMs());
            NxResponse response = client.Send(request);

            if (!response.Success || response.Data == null)
            {
                Console.WriteLine(JsonSerializer.Serialize(response, JsonOptions));
                return 2;
            }

            AssertionReport report = AssertionEngine.Evaluate(
                response.Data.BeforeSnapshot,
                response.Data.AfterSnapshot,
                rules);

            // 包装输出：保留完整响应 + 断言报告。
            var output = new
            {
                response = response,
                assertion = report
            };
            Console.WriteLine(JsonSerializer.Serialize(output, JsonOptions));

            return report.Passed ? 0 : 5;
        }

        private static int CmdExec(string[] args)
        {
            // exec <pid> <assemblyPath> [typeName] [methodName] [context]
            if (args.Length < 3)
            {
                Console.WriteLine(
                    "用法: exec <pid> <assemblyPath> [typeName] [methodName] [context]");
                return 1;
            }

            int pid = ParsePidFrom(args[1]);
            if (pid <= 0)
                return 1;

            NxRequest request = new NxRequest
            {
                RequestId = Guid.NewGuid().ToString("N"),
                Command = "load_and_run",
                Payload = new NxRequestPayload
                {
                    AssemblyPath = args[2],
                    TypeName = args.Length > 3 ? args[3] : "NX.LiveDebug.SamplePlugin.PluginEntry",
                    MethodName = args.Length > 4 ? args[4] : "Run",
                    Context = args.Length > 5 ? args[5] : "{}"
                }
            };

            PipeClient client = new PipeClient(
                "NX.LiveDebug." + pid,
                10000,
                PipeClient.ResolveExecTimeoutMs());

            NxResponse response = client.Send(request);
            Console.WriteLine(JsonSerializer.Serialize(response, JsonOptions));
            return response.Success ? 0 : 2;
        }

        /// <summary>
        /// run-source = 在 NX 进程内即时编译 C# 源码并执行。
        /// run-source &lt;pid&gt; &lt;源码或.cs文件路径&gt; [typeName] [methodName] [contextJson]
        /// 第二个参数若指向存在的文件则读文件为源码，否则视作内联源码字符串。
        /// </summary>
        private static int CmdRunSource(string[] args)
        {
            if (args.Length < 3)
            {
                Console.WriteLine(
                    "用法: run-source <pid> <源码或.cs文件路径> [typeName] [methodName] [contextJson]");
                return 1;
            }

            int pid = ParsePidFrom(args[1]);
            if (pid <= 0)
                return 1;

            string sourceArg = args[2];
            string sourceCode = sourceArg;
            if (File.Exists(sourceArg))
            {
                try
                {
                    sourceCode = File.ReadAllText(sourceArg);
                }
                catch (Exception ex)
                {
                    Console.WriteLine("读取源码文件失败: " + ex.Message);
                    return 3;
                }
            }

            NxRequest request = new NxRequest
            {
                RequestId = Guid.NewGuid().ToString("N"),
                Command = "run_source",
                Payload = new NxRequestPayload
                {
                    SourceCode = sourceCode,
                    TypeName = args.Length > 3 ? args[3] : null,
                    MethodName = args.Length > 4 ? args[4] : "Run",
                    Context = args.Length > 5 ? args[5] : "{}"
                }
            };

            PipeClient client = new PipeClient(
                "NX.LiveDebug." + pid,
                10000,
                PipeClient.ResolveExecTimeoutMs());
            NxResponse response = client.Send(request);
            Console.WriteLine(JsonSerializer.Serialize(response, JsonOptions));
            return response.Success ? 0 : 2;
        }

        private static int CmdPing(string[] args)
        {
            int pid = ParsePid(args);
            if (pid <= 0)
                return 1;
            return CmdPingPid(pid);
        }

        private static int CmdPingPid(int pid)
        {
            string pipeName = "NX.LiveDebug." + pid;

            Console.WriteLine("NX PID: " + pid);
            Console.WriteLine("Pipe: " + pipeName);
            Console.WriteLine("正在连接 Agent...");

            try
            {
                PipeClient client = new PipeClient(pipeName, 5000);
                string response = client.Ping();

                Console.WriteLine("Agent 响应: " + response);

                if (response == "PONG|" + pid)
                {
                    Console.WriteLine("通信验证成功！");
                    return 0;
                }

                Console.WriteLine("响应内容不符合预期。");
                return 2;
            }
            catch (TimeoutException)
            {
                Console.WriteLine("连接超时：Agent 尚未启动或 Pipe 不存在。");
                return 3;
            }
            catch (Exception ex)
            {
                Console.WriteLine("通信异常: " + ex);
                return 4;
            }
        }

        private static int ParsePid(string[] args)
        {
            if (args.Length < 2)
            {
                Console.WriteLine("缺少 NX 进程 PID。");
                return -1;
            }
            return ParsePidFrom(args[1]);
        }

        private static int ParsePidFrom(string text)
        {
            int pid;
            if (!int.TryParse(text, out pid))
            {
                Console.WriteLine("无效的 NX PID: " + text);
                return -1;
            }
            return pid;
        }

        private static void PrintUsage()
        {
            Console.WriteLine("NX.LiveDebug.Host - NX 自动化开发调试 Host");
            Console.WriteLine();
            Console.WriteLine("用法:");
            Console.WriteLine("  detect                          识别本机 NX 安装");
            Console.WriteLine("  list                            列出运行中的 NX 进程");
            Console.WriteLine("  launch                          启动独立 NX 实例");
            Console.WriteLine("  ping <pid>                      纯文本探针");
            Console.WriteLine("  probe <pid>                     检查 Agent 在线");
            Console.WriteLine("  status <pid>                    获取 NX 状态");
            Console.WriteLine("  part <pid>                      获取当前模型快照");
            Console.WriteLine("  logs <pid>                      获取 Agent 日志");
            Console.WriteLine("  exception <pid>                 获取最近异常");
            Console.WriteLine("  undo <pid>                      撤销到最近可见标记(测试后恢复模型)");
            Console.WriteLine("  cancel <pid>                    请求协作式取消(长任务插件需轮询标志)");
            Console.WriteLine("  runtime <pid>                   运行时诊断(活跃连接/取消标志)");
            Console.WriteLine("  build <项目或目录> [Debug|Release]  编译插件项目");
            Console.WriteLine("  deploy <源目录> [Builds根目录]  版本化部署 DLL/PDB");
            Console.WriteLine("  exec <pid> <dll> [type] [method] [json]  加载并运行插件(第二阶段)");
            Console.WriteLine("  run-source <pid> <源码或.cs文件> [type] [method] [json]");
            Console.WriteLine("                                  在 NX 内即时编译 C# 源码并执行(无需部署 DLL)");
            Console.WriteLine("  verify <pid> <dll> [type] [method] [json] <assertionsJson>");
            Console.WriteLine("                                  运行插件并对前后快照应用断言(第三阶段)");
            Console.WriteLine("                                  断言示例: [{\"field\":\"featureCount\",\"op\":\"delta\",\"expected\":1}]");
            Console.WriteLine("  shutdown <pid>                  关闭 Agent 服务");
            Console.WriteLine("  --mcp                           启动 MCP STDIO Server");
            Console.WriteLine("  <pid>                           兼容旧入口：PING 自检");
        }
    }
}
