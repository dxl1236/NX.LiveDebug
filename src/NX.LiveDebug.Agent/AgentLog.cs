using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace NX.LiveDebug.Agent
{
    /// <summary>
    /// Agent 统一日志。所有分类写入同一文件，便于 Host 通过 get_logs 取回。
    /// 支持并发锁保护、自动大小轮转以及流式尾部读取。
    /// </summary>
    public static class AgentLog
    {
        private static readonly object Sync = new object();
        private static readonly Encoding Utf8NoBom = new UTF8Encoding(false);
        private const long MaxLogBytes = 5 * 1024 * 1024; // 5 MB
        private static string _path;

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

        public static void Write(string category, string message)
        {
            try
            {
                lock (Sync)
                {
                    RotateIfTooLarge();

                    string line = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff")
                        + " [" + category + "] "
                        + message
                        + Environment.NewLine;

                    File.AppendAllText(LogPath, line, Utf8NoBom);
                }
            }
            catch
            {
                // 日志失败不得影响 NX 主流程。
            }
        }

        public static void Info(string message)
        {
            Write("INFO", message);
        }

        public static void Error(string message)
        {
            Write("ERROR", message);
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
