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

        private const int MaxServerInstances = 4;
        private static int _activeClients;

        /// <summary>
        /// 当前正在处理请求的客户端连接数（含 cancel 等控制命令）。
        /// </summary>
        public static int ActiveClients
        {
            get { return Volatile.Read(ref _activeClients); }
        }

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
                NamedPipeServerStream pipe = null;
                bool ownershipTransferred = false;
                try
                {
                    pipe = new NamedPipeServerStream(
                        PipeName,
                        PipeDirection.InOut,
                        MaxServerInstances,
                        PipeTransmissionMode.Byte,
                        PipeOptions.Asynchronous);

                    pipe.WaitForConnection();

                    if (!_running)
                    {
                        pipe.Dispose();
                        break;
                    }

                    // 每个连接在独立线程处理，使 cancel 能与运行中的 exec 并发。
                    // pipe 所有权移交给客户端线程（由 HandleClient 负责释放）。
                    // 注意：闭包捕获的是变量本身，不能在本轮把它置 null——
                    // 新线程可能在置 null 之后才读取，导致 HandleClient 收到 null。
                    // 用独立的局部变量交给闭包，并用 ownershipTransferred 标记跳过本轮释放。
                    NamedPipeServerStream clientPipe = pipe;
                    Interlocked.Increment(ref _activeClients);
                    ThreadStart clientStart = delegate { HandleClient(clientPipe); };
                    Thread clientThread = new Thread(clientStart);
                    clientThread.IsBackground = true;
                    clientThread.Name = "NX.LiveDebug.Client";
                    clientThread.Start();
                    ownershipTransferred = true; // 所有权已移交，避免本轮 finally 释放。
                }
                catch (Exception ex)
                {
                    AgentLog.Error("Pipe server loop error: " + ex);
                    Thread.Sleep(500);
                }
                finally
                {
                    // 只有未移交所有权的 pipe 才在本轮释放（新建失败 / WaitForConnection 失败 / 停止）。
                    if (!ownershipTransferred && pipe != null)
                        pipe.Dispose();
                }
            }

            AgentLog.Info("Pipe server loop exited.");
        }

        /// <summary>
        /// 在独立客户端线程处理单个连接。拥有 pipe 所有权，结束时释放。
        /// </summary>
        private static void HandleClient(NamedPipeServerStream pipe)
        {
            try
            {
                using (pipe)
                using (StreamReader reader =
                    new StreamReader(pipe, Encoding.UTF8, false, 1024, true))
                using (StreamWriter writer =
                    new StreamWriter(pipe, new UTF8Encoding(false), 1024, true))
                {
                    writer.AutoFlush = true;

                    string line = reader.ReadLine();
                    if (line == null)
                        return;

                    string responseLine = ProcessLine(line);

                    writer.WriteLine(responseLine);
                    writer.Flush();
                }
            }
            catch (Exception ex)
            {
                AgentLog.Error("Client connection error: " + ex);
            }
            finally
            {
                Interlocked.Decrement(ref _activeClients);
            }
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
