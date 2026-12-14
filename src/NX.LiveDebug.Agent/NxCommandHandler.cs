using System;
using System.Diagnostics;
using NX.LiveDebug.Contracts;

namespace NX.LiveDebug.Agent
{
    /// <summary>
    /// 命令处理器。负责解析命令、调度到 NX UI 主线程、捕获异常并封装响应。
    /// 任何触及 NX API 的命令都必须经 NxMainThreadDispatcher.Invoke 执行。
    ///
    /// 每条命令都在结构化日志中留下"开始 / 结束 / 耗时 / 成功与否"记录，
    /// 并以 requestId 作为关联 ID，使宿主仅凭日志即可追踪完整执行路径。
    /// </summary>
    public static class NxCommandHandler
    {
        private static volatile string _lastError;

        public static NxResponse Handle(NxRequest request)
        {
            Stopwatch sw = Stopwatch.StartNew();
            string requestId = request == null ? null : request.RequestId;
            AgentLog.BeginRequest(requestId);

            NxResponse response = new NxResponse
            {
                RequestId = requestId,
                Success = false,
                Data = new NxResponseData()
            };

            try
            {
                AgentLog.WriteStructured(
                    "CMD", "Command begin",
                    "command", request == null ? "<null>" : request.Command,
                    "requestId", requestId ?? "-");

                if (request == null || string.IsNullOrEmpty(request.Command))
                {
                    response.Error = BuildError(
                        new ArgumentException("Empty command."));
                    return response;
                }

                string command = request.Command.Trim().ToLowerInvariant();
                response.Data.Command = request.Command;
                response.Data.Pid = System.Diagnostics.Process.GetCurrentProcess().Id;
                response.Data.PipeName = AgentPipeServer.PipeName;

                switch (command)
                {
                    case "probe":
                        response.Data.Message = "Agent online.";
                        break;

                    case "get_status":
                        response.Data = NxMainThreadDispatcher.Invoke<NxResponseData>(
                            delegate
                            {
                                NxResponseData d = ModelInspector.GetStatus();
                                d.Command = request.Command;
                                d.Pid = response.Data.Pid;
                                d.PipeName = response.Data.PipeName;
                                return d;
                            });
                        break;

                    case "get_part_state":
                        response.Data.Snapshot =
                            NxMainThreadDispatcher.Invoke<ModelSnapshot>(
                                ModelInspector.Capture);
                        break;

                    case "load_and_run":
                    case "run_plugin":
                        // 插件加载与反射调用必须在 NX UI 主线程执行。
                        NxResponseData pluginData =
                            NxMainThreadDispatcher.Invoke<NxResponseData>(
                                delegate
                                {
                                    return PluginExecutor.Run(request.Payload);
                                });

                        pluginData.Command = request.Command;
                        pluginData.Pid = response.Data.Pid;
                        pluginData.PipeName = response.Data.PipeName;
                        response.Data = pluginData;
                        break;

                    case "run_source":
                        // 即时编译源码 + 反射调用，同样必须落在 NX UI 主线程。
                        // 编译阶段（读引用、CodeDom）也在主线程完成，确保 NXOpen 上下文就绪。
                        NxResponseData sourceData =
                            NxMainThreadDispatcher.Invoke<NxResponseData>(
                                delegate
                                {
                                    return PluginExecutor.RunSource(request.Payload);
                                });

                        sourceData.Command = request.Command;
                        sourceData.Pid = response.Data.Pid;
                        sourceData.PipeName = response.Data.PipeName;
                        response.Data = sourceData;
                        break;

                    case "get_logs":
                        response.Data.Message = AgentLog.ReadRequest(
                            request.Payload == null ? null : request.Payload.Context);
                        break;

                    case "undo_last":
                        // 撤销到最近的可见标记，恢复测试前的模型状态。
                        NxMainThreadDispatcher.Invoke(
                            delegate { ModelInspector.UndoLastVisible(); });
                        response.Data.Message = "Undone to last visible mark.";
                        break;

                    case "get_exception":
                        response.Data.Message = _lastError ?? string.Empty;
                        break;

                    case "cancel":
                        // 协作式取消：仅设置进程内标志，不调度 NX 主线程，
                        // 因此即使 exec 正在主线程运行，本命令也能并发送达。
                        // 长耗时插件需在循环中轮询 AgentCancellation.IsRequested。
                        AgentCancellation.Request();
                        response.Data.Message = "Cancellation requested.";
                        break;

                    case "get_runtime_status":
                        // 运行时诊断：活跃客户端连接数 + 取消标志状态。
                        response.Data.Command = request.Command;
                        response.Data.Message =
                            "activeClients=" + AgentPipeServer.ActiveClients +
                            " cancellationRequested=" + AgentCancellation.IsRequested;
                        break;

                    case "shutdown_agent":
                        response.Data.Message = "Agent shutdown requested.";
                        break;

                    default:
                        response.Error = new NxErrorInfo
                        {
                            Type = "UnknownCommand",
                            Message = "Unsupported command: " + request.Command
                        };
                        return response;
                }

                response.Success = true;
                return response;
            }
            catch (Exception ex)
            {
                _lastError = ex.ToString();
                string cmdName = request == null ? "<null>" : request.Command;
                AgentLog.Error("Command failed: " + cmdName + " | " + ex);
                response.Error = BuildError(ex);

                // 插件在抛异常前写入的轨迹不应丢失：异常路径同样带回响应。
                // 仅限插件命令，避免其他命令异常误带上一次执行的轨迹。
                bool isPluginCommand =
                    string.Equals(cmdName, "load_and_run", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(cmdName, "run_plugin", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(cmdName, "run_source", StringComparison.OrdinalIgnoreCase);
                if (isPluginCommand)
                {
                    if (response.Data == null)
                        response.Data = new NxResponseData();
                    if (response.Data.Trace == null ||
                        response.Data.Trace.Length == 0)
                    {
                        response.Data.Trace = PluginExecutor.LastTrace;
                    }
                }

                return response;
            }
            finally
            {
                sw.Stop();
                AgentLog.WriteStructured(
                    "CMD", "Command end",
                    "command", request == null ? "<null>" : request.Command,
                    "success", response.Success.ToString(),
                    "elapsedMs", sw.ElapsedMilliseconds.ToString(),
                    "traceEvents", response.Data == null || response.Data.Trace == null
                        ? "0"
                        : response.Data.Trace.Length.ToString());
                AgentLog.EndRequest();
            }
        }

        private static NxErrorInfo BuildError(Exception ex)
        {
            if (ex == null)
                return null;

            NxErrorInfo info = new NxErrorInfo
            {
                Type = ex.GetType().FullName,
                Message = ex.Message,
                StackTrace = ex.StackTrace
            };

            // 反射调用异常常被包装在 TargetInvocationException 中。
            Exception inner = ex.InnerException;
            if (inner != null)
            {
                info.InnerType = inner.GetType().FullName;
                info.InnerMessage = inner.Message;
            }

            // 源码编译失败：把逐条编译错误放进 InnerMessage，
            // 使 Host 无需解析 Message 文本即可展示具体行号与错误码。
            SourceCompiler.SourceCompileException compileEx =
                ex as SourceCompiler.SourceCompileException;
            if (compileEx == null && inner != null)
                compileEx = inner as SourceCompiler.SourceCompileException;
            if (compileEx != null && compileEx.Errors.Length > 0)
            {
                info.InnerType = typeof(SourceCompiler.SourceCompileException).FullName;
                info.InnerMessage = string.Join("\n", compileEx.Errors);
            }

            return info;
        }
    }
}
