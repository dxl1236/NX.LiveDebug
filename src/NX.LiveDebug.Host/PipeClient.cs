using System;
using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using NX.LiveDebug.Contracts;

namespace NX.LiveDebug.Host
{
    public class PipeClient
    {
        private static readonly JsonSerializerOptions JsonOptions =
            new JsonSerializerOptions
            {
                PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
                PropertyNameCaseInsensitive = true
            };

        private static readonly Encoding Utf8NoBom = new UTF8Encoding(false);

        private readonly string _pipeName;
        private readonly int _connectTimeoutMs;
        private readonly int _readTimeoutMs;

        public PipeClient(string pipeName, int timeoutMs)
            : this(pipeName, timeoutMs, timeoutMs)
        {
        }

        public PipeClient(string pipeName, int connectTimeoutMs, int readTimeoutMs)
        {
            _pipeName = pipeName;
            _connectTimeoutMs = connectTimeoutMs;
            _readTimeoutMs = readTimeoutMs;
        }

        /// <summary>
        /// 获取插件执行默认超时（毫秒）。可通过 NXLIVEDEBUG_EXEC_TIMEOUT_MS 覆盖，默认 300000ms（5 分钟），
        /// 以兼容 VS 断点暂停场景，同时防止 NX 模态对话框导致无限期挂起。
        /// </summary>
        public static int ResolveExecTimeoutMs(int defaultMs = 300000)
        {
            string raw = Environment.GetEnvironmentVariable("NXLIVEDEBUG_EXEC_TIMEOUT_MS");
            int parsed;
            if (!string.IsNullOrWhiteSpace(raw) && int.TryParse(raw.Trim(), out parsed) && parsed > 0)
                return parsed;
            return defaultMs;
        }

        public NxResponse Send(NxRequest request)
        {
            string requestJson = JsonSerializer.Serialize(request, JsonOptions);
            string responseLine = SendRawLine(requestJson);

            if (string.IsNullOrEmpty(responseLine))
                throw new IOException("Agent 返回空响应。");

            return JsonSerializer.Deserialize<NxResponse>(responseLine, JsonOptions);
        }

        /// <summary>
        /// 纯文本 PING 兼容探针，用于快速检测 Agent 在线。
        /// </summary>
        public string Ping()
        {
            return SendRawLine("PING") ?? string.Empty;
        }

        private string SendRawLine(string lineToSend)
        {
            using (NamedPipeClientStream pipe =
                new NamedPipeClientStream(
                    ".",
                    _pipeName,
                    PipeDirection.InOut,
                    PipeOptions.Asynchronous))
            {
                pipe.Connect(_connectTimeoutMs);

                using (StreamReader reader =
                    new StreamReader(pipe, Encoding.UTF8, false, 1024, true))
                using (StreamWriter writer =
                    new StreamWriter(pipe, Utf8NoBom, 1024, true))
                {
                    writer.AutoFlush = true;
                    writer.WriteLine(lineToSend);
                    writer.Flush();

                    Task<string> readTask = reader.ReadLineAsync();
                    if (_readTimeoutMs > 0 && !readTask.Wait(_readTimeoutMs))
                    {
                        throw new TimeoutException(
                            "等待 Agent 响应超时（>" + _readTimeoutMs + "ms），" +
                            "NX 可能正处于模态对话框或断点暂停状态。");
                    }

                    return readTask.GetAwaiter().GetResult();
                }
            }
        }
    }
}
