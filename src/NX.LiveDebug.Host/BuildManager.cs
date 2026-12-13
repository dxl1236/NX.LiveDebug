using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading.Tasks;

namespace NX.LiveDebug.Host
{
    /// <summary>
    /// 插件编译管理。调用 dotnet build 编译指定项目。
    /// </summary>
    public static class BuildManager
    {
        public class BuildResult
        {
            public bool Success { get; set; }
            public int ExitCode { get; set; }
            public string Output { get; set; }
        }

        public static BuildResult Build(
            string projectPath,
            string configuration,
            int timeoutMs = 180000,
            bool uniqueAssemblyIdentity = false)
        {
            if (string.IsNullOrEmpty(projectPath))
                throw new FileNotFoundException("项目路径不能为空。");

            // 若传入目录，自动查找其中的 .csproj。
            if (Directory.Exists(projectPath))
            {
                string[] projects = Directory.GetFiles(projectPath, "*.csproj");
                if (projects.Length == 0)
                    throw new FileNotFoundException("目录中未找到 .csproj: " + projectPath);
                projectPath = projects[0];
            }

            if (!File.Exists(projectPath))
                throw new FileNotFoundException("项目文件不存在: " + projectPath);

            if (string.IsNullOrEmpty(configuration))
                configuration = "Debug";

            Encoding utf8 = new UTF8Encoding(false);
            string buildIdentity = Guid.NewGuid().ToString("N");
            string arguments = "build \"" + projectPath + "\" -c " + configuration + " -v m";
            if (uniqueAssemblyIdentity)
                arguments += " -p:LiveDebugBuildIdentity=" + buildIdentity;

            ProcessStartInfo startInfo = new ProcessStartInfo("dotnet")
            {
                Arguments = arguments,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = utf8,
                StandardErrorEncoding = utf8,
                UseShellExecute = false,
                CreateNoWindow = true
            };

            using (Process process = new Process())
            {
                process.StartInfo = startInfo;
                process.Start();

                // 并行读取 stdout/stderr，避免任一缓冲区满导致经典管道死锁。
                Task<string> stdoutTask = process.StandardOutput.ReadToEndAsync();
                Task<string> stderrTask = process.StandardError.ReadToEndAsync();

                if (!process.WaitForExit(timeoutMs))
                {
                    try { process.Kill(true); } catch { }
                    throw new TimeoutException(
                        "dotnet build 超时（>" + timeoutMs + "ms）: " + projectPath);
                }

                string stdout = stdoutTask.GetAwaiter().GetResult();
                string stderr = stderrTask.GetAwaiter().GetResult();

                string combined = string.IsNullOrWhiteSpace(stderr)
                    ? stdout
                    : stdout + Environment.NewLine + stderr;

                return new BuildResult
                {
                    Success = process.ExitCode == 0,
                    ExitCode = process.ExitCode,
                    Output = uniqueAssemblyIdentity
                        ? "Assembly identity suffix: " + buildIdentity + Environment.NewLine + combined
                        : combined
                };
            }
        }
    }
}
