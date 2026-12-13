using System;
using NX.LiveDebug.Contracts;

namespace NX.LiveDebug.Agent
{
    /// <summary>
    /// 命令处理器。负责解析命令、调度到 NX UI 主线程、捕获异常并封装响应。
    /// 任何触及 NX API 的命令都必须经 NxMainThreadDispatcher.Invoke 执行。
    /// </summary>
    public static class NxCommandHandler
    {
        private static volatile string _lastError;

        public static NxResponse Handle(NxRequest request)
        {
            NxResponse response = new NxResponse
            {
                RequestId = request == null ? null : request.RequestId,
                Success = false,
                Data = new NxResponseData()
            };

            try
            {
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

                    case "get_logs":
                        response.Data.Message = AgentLog.ReadTail(200);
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
                return response;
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

            return info;
        }
    }
}
