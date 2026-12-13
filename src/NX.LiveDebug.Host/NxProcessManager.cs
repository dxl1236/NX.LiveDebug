using System;
using System.Collections.Generic;
using System.Diagnostics;

namespace NX.LiveDebug.Host
{
    public class NxProcessInfo
    {
        public int Pid { get; set; }
        public string ProcessName { get; set; }
        public string Path { get; set; }
        public string PipeName { get; set; }
    }

    /// <summary>
    /// NX 进程管理。查找/启动 ugraf.exe，并推导 Agent 管道名。
    /// </summary>
    public static class NxProcessManager
    {
        public static List<NxProcessInfo> FindRunning()
        {
            List<NxProcessInfo> result = new List<NxProcessInfo>();

            foreach (Process process in Process.GetProcessesByName("ugraf"))
            {
                using (process)
                {
                    try
                    {
                        result.Add(new NxProcessInfo
                        {
                            Pid = process.Id,
                            ProcessName = process.ProcessName,
                            Path = SafeGetPath(process),
                            PipeName = "NX.LiveDebug." + process.Id
                        });
                    }
                    catch
                    {
                        // 进程可能在枚举期间退出。
                    }
                }
            }

            return result;
        }

        private static string SafeGetPath(Process process)
        {
            try
            {
                return process.MainModule.FileName;
            }
            catch
            {
                return null;
            }
        }

        public static NxProcessInfo Launch(NxInstallInfo install)
        {
            if (install == null || !install.IsValid)
                throw new InvalidOperationException(
                    "没有有效的 NX 安装信息，无法启动实例。");

            ProcessStartInfo startInfo =
                new ProcessStartInfo(install.UgrafPath);

            startInfo.WorkingDirectory =
                System.IO.Path.GetDirectoryName(install.UgrafPath);

            // UseShellExecute=false 下，子进程会继承父进程的 stdout/stderr 句柄，
            // 导致调用方（如管道/head）一直等到 NX 退出才收到 EOF。
            // 显式重定向并立即开始读取，避免句柄传递造成调用方挂起。
            startInfo.UseShellExecute = false;
            startInfo.RedirectStandardOutput = true;
            startInfo.RedirectStandardError = true;

            Process process = Process.Start(startInfo);
            if (process == null)
                throw new InvalidOperationException("无法启动 NX 进程: " + install.UgrafPath);

            // 异步 draining，防止 NX 输出填满缓冲区而阻塞；不把内容显示出来。
            // 用 ContinueWith 丢弃结果，避免未观察的任务异常。
            process.StandardOutput.ReadToEndAsync().ContinueWith(
                t => { var ignored = t.Exception; });
            process.StandardError.ReadToEndAsync().ContinueWith(
                t => { var ignored = t.Exception; });

            return new NxProcessInfo
            {
                Pid = process.Id,
                ProcessName = process.ProcessName,
                Path = install.UgrafPath,
                PipeName = "NX.LiveDebug." + process.Id
            };
        }
    }
}
