using System;
using System.IO;
using System.Linq;

namespace NX.LiveDebug.Host
{
    /// <summary>
    /// 版本化部署管理。每次构建复制到新的 Build_XXX 目录，
    /// 避免覆盖 .NET Framework AppDomain 中已加载的 DLL。
    /// </summary>
    public static class DeployManager
    {
        public class DeployResult
        {
            public bool Success { get; set; }
            public string TargetDirectory { get; set; }
            public string[] Files { get; set; }
            public string Message { get; set; }
        }

        /// <summary>
        /// 解析默认 Builds 根目录：
        /// 1) 环境变量 NXLIVEDEBUG_BUILDS
        /// 2) 从当前目录或程序目录向上查找包含 NX.LiveDebug.sln / Builds 的仓库根目录
        /// 3) 回退到 AppContext.BaseDirectory\Builds
        /// </summary>
        public static string ResolveDefaultBuildsRoot()
        {
            string fromEnv = Environment.GetEnvironmentVariable("NXLIVEDEBUG_BUILDS");
            if (!string.IsNullOrWhiteSpace(fromEnv))
                return Path.GetFullPath(fromEnv.Trim());

            string[] probeStarts =
            {
                Environment.CurrentDirectory,
                AppContext.BaseDirectory
            };

            foreach (string start in probeStarts)
            {
                if (string.IsNullOrEmpty(start))
                    continue;

                DirectoryInfo dir = new DirectoryInfo(start);
                for (int i = 0; i < 8 && dir != null; i++)
                {
                    string sln = Path.Combine(dir.FullName, "NX.LiveDebug.sln");
                    string builds = Path.Combine(dir.FullName, "Builds");
                    if (File.Exists(sln) || Directory.Exists(builds))
                        return builds;

                    dir = dir.Parent;
                }
            }

            return Path.Combine(AppContext.BaseDirectory, "Builds");
        }

        /// <summary>
        /// 把源目录中的 DLL/PDB 复制到 Builds 下新的版本目录。
        /// </summary>
        public static DeployResult Deploy(
            string sourceDirectory,
            string buildsRoot)
        {
            if (string.IsNullOrEmpty(sourceDirectory) ||
                !Directory.Exists(sourceDirectory))
                throw new DirectoryNotFoundException(
                    "源目录不存在: " + sourceDirectory);

            if (string.IsNullOrWhiteSpace(buildsRoot))
                buildsRoot = ResolveDefaultBuildsRoot();

            string[] files = Directory.GetFiles(sourceDirectory)
                .Where(f =>
                {
                    string ext = Path.GetExtension(f).ToLowerInvariant();
                    if (ext != ".dll" && ext != ".pdb")
                        return false;

                    // NX 进程自带 CLR 与 BCL，不部署系统/运行时程序集，
                    // 只部署插件自身与自定义依赖（如 Contracts）。
                    string name = Path.GetFileNameWithoutExtension(f);
                    if (name.StartsWith("System.", StringComparison.OrdinalIgnoreCase)
                        || name.StartsWith("Microsoft.", StringComparison.OrdinalIgnoreCase)
                        || name.Equals("netstandard", StringComparison.OrdinalIgnoreCase)
                        || name.Equals("mscorlib", StringComparison.OrdinalIgnoreCase))
                        return false;

                    return true;
                })
                .ToArray();

            if (files.Length == 0)
            {
                return new DeployResult
                {
                    Success = false,
                    TargetDirectory = null,
                    Files = Array.Empty<string>(),
                    Message = "源目录中未找到可部署的插件 DLL/PDB: " + sourceDirectory
                };
            }

            Directory.CreateDirectory(buildsRoot);

            int next = NextBuildNumber(buildsRoot);
            string target = Path.Combine(
                buildsRoot, "Build_" + next.ToString("D3"));

            Directory.CreateDirectory(target);

            foreach (string file in files)
            {
                string dest = Path.Combine(target, Path.GetFileName(file));
                File.Copy(file, dest, true);
            }

            return new DeployResult
            {
                Success = true,
                TargetDirectory = target,
                Files = files.Select(Path.GetFileName).ToArray(),
                Message = "已部署 " + files.Length + " 个文件到 " + target
            };
        }

        private static int NextBuildNumber(string buildsRoot)
        {
            int max = 0;

            foreach (string dir in Directory.GetDirectories(buildsRoot))
            {
                string name = Path.GetFileName(dir);
                if (!name.StartsWith("Build_", StringComparison.OrdinalIgnoreCase))
                    continue;

                string number = name.Substring("Build_".Length);
                int value;
                if (int.TryParse(number, out value) && value > max)
                    max = value;
            }

            return max + 1;
        }
    }
}
