using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using Microsoft.Win32;

namespace NX.LiveDebug.Host
{
    public class NxInstallInfo
    {
        public string InstallPath { get; set; }
        public string UgrafPath { get; set; }
        public string NxOpenPath { get; set; }
        public string Version { get; set; }
        public string RegistrySource { get; set; }
        public bool IsValid { get; set; }
        public string ValidationNote { get; set; }
    }

    /// <summary>
    /// NX 安装环境识别。多注册表位置 + 环境变量候选 + 文件验证。
    /// 不把任何单一注册表键当作固定标准，候选必须通过文件验证。
    /// </summary>
    public static class NxInstallFinder
    {
        private static readonly string[] CandidateRoots =
        {
            @"SOFTWARE\Siemens",
            @"SOFTWARE\Unigraphics Solutions",
            @"SOFTWARE\WOW6432Node\Siemens",
            @"SOFTWARE\WOW6432Node\Unigraphics Solutions",
            @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall",
            @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall"
        };

        private static readonly string[] ValueNames =
        {
            "UGII_BASE_DIR",
            "InstallLocation",
            "DisplayName",
            "DisplayVersion"
        };

        public static List<NxInstallInfo> DetectAll()
        {
            List<string> candidates = new List<string>();

            foreach (string root in CandidateRoots)
            {
                CollectFromRegistry(Registry.LocalMachine, root, candidates);
                CollectFromRegistry(Registry.CurrentUser, root, candidates);
            }

            CollectFromEnvironment("UGII_BASE_DIR", candidates);
            CollectFromEnvironment("UGII_ROOT_DIR", candidates);

            List<NxInstallInfo> results = new List<NxInstallInfo>();
            HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (string candidate in candidates)
            {
                string path = NormalizePath(candidate);
                if (string.IsNullOrEmpty(path) || !seen.Add(path))
                    continue;

                NxInstallInfo info = ValidateInstall(path);
                if (info != null)
                    results.Add(info);
            }

            // 版本匹配的优先靠前（NX12.0.2 目标）。
            results.Sort(delegate(NxInstallInfo a, NxInstallInfo b)
            {
                int aTarget = IsTargetVersion(a) ? 0 : 1;
                int bTarget = IsTargetVersion(b) ? 0 : 1;
                return aTarget.CompareTo(bTarget);
            });

            return results;
        }

        public static NxInstallInfo DetectBest()
        {
            List<NxInstallInfo> all = DetectAll();
            foreach (NxInstallInfo info in all)
            {
                if (IsTargetVersion(info))
                    return info;
            }
            return all.Count > 0 ? all[0] : null;
        }

        private static bool IsTargetVersion(NxInstallInfo info)
        {
            if (info == null || info.Version == null)
                return false;
            return info.Version.StartsWith("12.0", StringComparison.Ordinal);
        }

        private static void CollectFromRegistry(
            RegistryKey hive,
            string subKeyPath,
            List<string> candidates)
        {
            try
            {
                using (RegistryKey key = hive.OpenSubKey(subKeyPath))
                {
                    if (key == null)
                        return;

                    foreach (string valueName in ValueNames)
                    {
                        object value = key.GetValue(valueName);
                        if (value != null)
                            candidates.Add(value.ToString());
                    }

                    foreach (string childName in key.GetSubKeyNames())
                    {
                        try
                        {
                            using (RegistryKey child =
                                key.OpenSubKey(childName))
                            {
                                if (child == null)
                                    continue;

                                foreach (string valueName in ValueNames)
                                {
                                    object value = child.GetValue(valueName);
                                    if (value != null)
                                        candidates.Add(value.ToString());
                                }
                            }
                        }
                        catch
                        {
                            // 单个子键读取失败不影响整体。
                        }
                    }
                }
            }
            catch
            {
                // 注册表访问失败不影响整体。
            }
        }

        private static void CollectFromEnvironment(
            string name,
            List<string> candidates)
        {
            string value = Environment.GetEnvironmentVariable(name);
            if (!string.IsNullOrEmpty(value))
                candidates.Add(value);
        }

        private static string NormalizePath(string raw)
        {
            if (string.IsNullOrEmpty(raw))
                return null;

            string value = raw.Trim().Trim('"');

            // 去掉尾部目录分隔符，避免同一路径产生重复候选。
            value = value.TrimEnd(
                System.IO.Path.DirectorySeparatorChar,
                System.IO.Path.AltDirectorySeparatorChar);

            if (value.Length == 0)
                return null;

            // InstallLocation 可能带 \Installer 等后缀，向上回溯直到找到 ugraf.exe。
            DirectoryInfo dir = null;
            try
            {
                if (Directory.Exists(value))
                    dir = new DirectoryInfo(value);
                else if (File.Exists(value))
                    dir = new DirectoryInfo(Path.GetDirectoryName(value));
            }
            catch
            {
                return null;
            }

            for (int i = 0; i < 4 && dir != null; i++)
            {
                string ugraf = Path.Combine(dir.FullName, @"NXBIN\ugraf.exe");
                if (File.Exists(ugraf))
                    return dir.FullName;

                string managed = Path.Combine(
                    dir.FullName, @"NXBIN\managed\NXOpen.dll");
                if (File.Exists(managed))
                    return dir.FullName;

                dir = dir.Parent;
            }

            return null;
        }

        private static NxInstallInfo ValidateInstall(string installPath)
        {
            string ugraf = Path.Combine(installPath, @"NXBIN\ugraf.exe");
            string nxOpen = Path.Combine(
                installPath, @"NXBIN\managed\NXOpen.dll");

            if (!File.Exists(ugraf) || !File.Exists(nxOpen))
                return null;

            string version = null;
            try
            {
                version = FileVersionInfo.GetVersionInfo(ugraf).ProductVersion;
                if (string.IsNullOrEmpty(version))
                    version = FileVersionInfo.GetVersionInfo(ugraf).FileVersion;
            }
            catch
            {
                // 版本读取失败不否定安装有效性。
            }

            return new NxInstallInfo
            {
                InstallPath = installPath,
                UgrafPath = ugraf,
                NxOpenPath = nxOpen,
                Version = version,
                IsValid = true,
                RegistrySource = "registry-or-environment",
                ValidationNote = "ugraf.exe 与 NXOpen.dll 文件验证通过"
            };
        }
    }
}
