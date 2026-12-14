using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using NX.LiveDebug.Contracts;

namespace NX.LiveDebug.Agent
{
    /// <summary>
    /// Agent 统一日志。所有分类写入同一文件，便于 Host 通过 get_logs 取回。
    /// 支持结构化键值字段、请求关联 ID、并发锁保护、自动大小轮转以及流式尾部读取。
    ///
    /// 设计目标：让宿主/AI 仅凭日志即可还原一次命令的执行路径与关键变量，
    /// 不必依赖 Visual Studio 断点调试。
    /// </summary>
    public static class AgentLog
    {
        private static readonly object Sync = new object();
        private static readonly Encoding Utf8NoBom = new UTF8Encoding(false);
        private const long MaxLogBytes = 5 * 1024 * 1024; // 5 MB
        private static string _path;
        private static string _correlationId;

        public static string LogPath
        {
            get
            {
                if (_path == null)
                    _path = Path.Combine(
                        Path.GetTempPath(),
                        "NX.LiveDebug.Agent.log");
                return _path;
            }
        }

        /// <summary>当前请求 ID；由 NxCommandHandler 在命令开始时设置。</summary>
        public static string CorrelationId
        {
            get { lock (Sync) { return _correlationId; } }
        }

        /// <summary>进入一个请求的作用域，后续日志自动带上 rid 标记。</summary>
        public static void BeginRequest(string requestId)
        {
            lock (Sync)
            {
                _correlationId = string.IsNullOrEmpty(requestId) ? "-" : requestId;
            }
        }

        /// <summary>结束请求作用域。</summary>
        public static void EndRequest()
        {
            lock (Sync)
            {
                _correlationId = null;
            }
        }

        /// <summary>写入一条日志。保留原有两参数签名，向后兼容。</summary>
        public static void Write(string category, string message)
        {
            try
            {
                lock (Sync)
                {
                    RotateIfTooLarge();
                    File.AppendAllText(LogPath, FormatLine(category, message), Utf8NoBom);
                }
            }
            catch
            {
                // 日志失败不得影响 NX 主流程。
            }
        }

        /// <summary>
        /// 写入一条结构化日志，键值对以 " | k=v" 形式附加在消息尾部，
        /// 既保持纯文本可读，也便于 AI 直接解析。
        /// </summary>
        public static void WriteStructured(
            string category, string message, params string[] keyValuePairs)
        {
            StringBuilder sb = new StringBuilder(message ?? string.Empty);
            if (keyValuePairs != null)
            {
                for (int i = 0; i + 1 < keyValuePairs.Length; i += 2)
                {
                    sb.Append(" | ")
                      .Append(keyValuePairs[i] ?? "?")
                      .Append('=')
                      .Append(keyValuePairs[i + 1] ?? "<null>");
                }
            }
            Write(category, sb.ToString());
        }

        public static void Info(string message)
        {
            Write("INFO", message);
        }

        public static void Warn(string message)
        {
            Write("WARN", message);
        }

        public static void Error(string message)
        {
            Write("ERROR", message);
        }

        /// <summary>把一次插件执行的全部轨迹事件逐条落盘，供 get_logs 取回。</summary>
        public static void TraceEvents(TraceEvent[] events)
        {
            if (events == null || events.Length == 0)
                return;

            foreach (TraceEvent ev in events)
            {
                if (ev == null)
                    continue;

                var fields = new List<string>();
                fields.Add("seq");
                fields.Add(ev.Seq.ToString());
                fields.Add("stage");
                fields.Add(ev.Stage ?? string.Empty);

                if (ev.Fields != null)
                {
                    foreach (TraceField field in ev.Fields)
                    {
                        if (field == null || string.IsNullOrEmpty(field.Name))
                            continue;
                        fields.Add(field.Name);
                        fields.Add(field.Value ?? string.Empty);
                    }
                }

                WriteStructured("TRACE", ev.Message ?? string.Empty, fields.ToArray());
            }
        }

        /// <summary>记录模型快照摘要，用于对比插件执行前后的状态。</summary>
        public static void SnapshotSummary(string label, ModelSnapshot s)
        {
            if (s == null)
            {
                WriteStructured("SNAP", label + ": <null>");
                return;
            }

            WriteStructured("SNAP", label,
                "part", s.PartName ?? string.Empty,
                "body", s.BodyCount.ToString(),
                "solidBody", s.SolidBodyCount.ToString(),
                "sheetBody", s.SheetBodyCount.ToString(),
                "feature", s.FeatureCount.ToString(),
                "object", s.ObjectCount.ToString());
        }

        private static string FormatLine(string category, string message)
        {
            string rid;
            lock (Sync)
            {
                rid = _correlationId;
            }

            string ridPart = rid == null ? string.Empty : " [rid=" + rid + "]";
            return DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff")
                + " [" + (category ?? "INFO") + "]"
                + ridPart + " "
                + (message ?? string.Empty)
                + Environment.NewLine;
        }

        /// <summary>
        /// 读取日志尾部若干行，供 get_logs 命令返回。
        /// 使用固定容量队列流式读取，避免大日志文件占用过多内存。
        /// </summary>
        public static string ReadTail(int maxLines)
        {
            try
            {
                if (maxLines <= 0)
                    maxLines = 200;

                lock (Sync)
                {
                    if (!File.Exists(LogPath))
                        return string.Empty;

                    Queue<string> tail = new Queue<string>(maxLines);
                    using (StreamReader reader = new StreamReader(LogPath, Utf8NoBom, true))
                    {
                        string line;
                        while ((line = reader.ReadLine()) != null)
                        {
                            if (tail.Count == maxLines)
                                tail.Dequeue();
                            tail.Enqueue(line);
                        }
                    }

                    return string.Join(Environment.NewLine, tail.ToArray());
                }
            }
            catch
            {
                return string.Empty;
            }
        }

        public static string ReadRequest(string requestId)
        {
            if (string.IsNullOrWhiteSpace(requestId))
                return ReadTail(200);
            string marker = "[rid=" + requestId.Trim() + "]";
            try
            {
                lock (Sync)
                {
                    List<string> matches = new List<string>();
                    string[] paths = { LogPath + ".1", LogPath };
                    foreach (string path in paths)
                    {
                        if (!File.Exists(path)) continue;
                        using (StreamReader reader = new StreamReader(path, Utf8NoBom, true))
                        {
                            string line;
                            while ((line = reader.ReadLine()) != null)
                                if (line.IndexOf(marker, StringComparison.Ordinal) >= 0)
                                    matches.Add(line);
                        }
                    }
                    return string.Join(Environment.NewLine, matches.ToArray());
                }
            }
            catch (Exception ex) { return "log_read_error=" + ex.Message; }
        }

        private static void RotateIfTooLarge()
        {
            try
            {
                FileInfo info = new FileInfo(LogPath);
                if (!info.Exists || info.Length < MaxLogBytes)
                    return;

                string backupPath = LogPath + ".1";
                if (File.Exists(backupPath))
                    File.Delete(backupPath);
                File.Move(LogPath, backupPath);
            }
            catch
            {
                // 轮转失败不阻断写入。
            }
        }
    }
}
