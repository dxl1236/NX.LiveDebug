using System;
using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Threading;
using NX.LiveDebug.Contracts;

namespace NX.LiveDebug.Agent
{
    /// <summary>
    /// Named Pipe 服务。接收线程只负责 I/O 与 JSON 编解码；
    /// 触及 NX API 的命令由 NxCommandHandler 统一调度到 NX UI 主线程。
    /// </summary>
    public static class AgentPipeServer
    {
        private static Thread _thread;
        private static volatile bool _running;

        public static string PipeName
        {
            get
            {
                return "NX.LiveDebug." +
                       System.Diagnostics.Process.GetCurrentProcess().Id;
            }
        }

        public static bool IsRunning
        {
            get { return _running; }
        }

        public static void Start()
        {
            if (_running)
                return;

            _running = true;

            _thread = new Thread(ServerLoop);
            _thread.IsBackground = true;
            _thread.Name = "NX.LiveDebug.PipeServer";
            _thread.Start();

            AgentLog.Info("Pipe server started. Name=" + PipeName);
        }

        public static void Stop()
        {
            _running = false;
            AgentLog.Info("Pipe server stop requested.");
        }

        private static void ServerLoop()
        {
            while (_running)
            {
                try
                {
                    using (NamedPipeServerStream pipe =
                        new NamedPipeServerStream(
                            PipeName,
                            PipeDirection.InOut,
                            1,
                            PipeTransmissionMode.Byte,
                            PipeOptions.None))
                    {
                        pipe.WaitForConnection();

                        if (!_running)
                            break;

                        using (StreamReader reader =
                            new StreamReader(
                                pipe, Encoding.UTF8, false, 1024, true))
                        using (StreamWriter writer =
                            new StreamWriter(
                                pipe, new UTF8Encoding(false), 1024, true))
                        {
                            writer.AutoFlush = true;

                            string line = reader.ReadLine();
                            if (line == null)
                                continue;

                            string responseLine = ProcessLine(line);

                            writer.WriteLine(responseLine);
                            writer.Flush();
                        }
                    }
                }
                catch (Exception ex)
                {
                    AgentLog.Error("Pipe server loop error: " + ex);
                    Thread.Sleep(500);
                }
            }

            AgentLog.Info("Pipe server loop exited.");
        }

        private static string ProcessLine(string line)
        {
            try
            {
                // 兼容旧版 Host 的纯文本 PING 探针。
                if (string.Equals(line, "PING", StringComparison.OrdinalIgnoreCase))
                {
                    return "PONG|" +
                           System.Diagnostics.Process.GetCurrentProcess().Id;
                }

                NxRequest request = AgentJson.Deserialize<NxRequest>(line);

                NxResponse response = NxCommandHandler.Handle(request);

                if (string.Equals(
                        request.Command,
                        "shutdown_agent",
                        StringComparison.OrdinalIgnoreCase))
                {
                    // 响应写出后再停止服务，由 ServerLoop 下一轮体现。
                    Stop();
                }

                return AgentJson.Serialize(response);
            }
            catch (Exception ex)
            {
                AgentLog.Error("Failed to process line: " + ex);

                NxResponse errorResponse = new NxResponse
                {
                    Success = false,
                    Error = new NxErrorInfo
                    {
                        Type = ex.GetType().FullName,
                        Message = ex.Message,
                        StackTrace = ex.StackTrace
                    },
                    Data = new NxResponseData()
                };

                return AgentJson.Serialize(errorResponse);
            }
        }
    }
}
