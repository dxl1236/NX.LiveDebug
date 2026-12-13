using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using NX.LiveDebug.Contracts;

namespace NX.LiveDebug.Agent
{
    /// <summary>
    /// 测试插件加载器。在 NX 进程内以独立加载上下文加载 DLL，
    /// 并定位指定的静态方法入口。
    ///
    /// 约定：入口为 public static string Method(string jsonContext)。
    /// 不做自动类型扫描，入口必须由请求显式指定。
    /// </summary>
    public static class PluginLoader
    {
        private static readonly object ResolveSync = new object();
        private static readonly List<string> PluginDirectories = new List<string>();
        private static bool _resolveHooked;
        private static string _currentPluginDirectory;

        /// <summary>
        /// 加载程序集并调用指定入口。调用方需保证运行在 NX UI 主线程。
        /// </summary>
        public static PluginExecResult LoadAndInvoke(
            string assemblyPath,
            string typeName,
            string methodName,
            string context)
        {
            if (string.IsNullOrEmpty(assemblyPath))
                throw new ArgumentException("assemblyPath 不能为空。");
            if (string.IsNullOrEmpty(typeName))
                throw new ArgumentException("typeName 不能为空。");
            if (string.IsNullOrEmpty(methodName))
                throw new ArgumentException("methodName 不能为空。");

            if (!File.Exists(assemblyPath))
                throw new FileNotFoundException(
                    "插件 DLL 不存在: " + assemblyPath);

            RegisterPluginDirectory(Path.GetDirectoryName(assemblyPath));

            DateTime started = DateTime.Now;
            Stopwatch sw = Stopwatch.StartNew();

            // Byte-array loading does not isolate assemblies with the same identity
            // in the NX .NET Framework AppDomain. Require each build to have a
            // unique assembly identity; otherwise fail clearly instead of silently
            // returning an already-loaded version.
            byte[] assemblyBytes = File.ReadAllBytes(assemblyPath);
            string pdbPath = Path.ChangeExtension(assemblyPath, ".pdb");
            AssemblyName requestedIdentity = AssemblyName.GetAssemblyName(assemblyPath);
            Assembly alreadyLoaded = FindLoadedAssembly(requestedIdentity);
            if (alreadyLoaded != null)
            {
                string loadedPath = SafeAssemblyLocation(alreadyLoaded);
                if (!string.Equals(loadedPath, Path.GetFullPath(assemblyPath), StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException(
                        "检测到相同程序集身份已加载，拒绝静默执行旧版本。请为每次插件构建设置唯一 AssemblyName。" +
                        " requested=" + assemblyPath + " loaded=" + loadedPath +
                        " identity=" + requestedIdentity.FullName);
            }

            Assembly assembly = Assembly.LoadFrom(assemblyPath);
            AgentLog.Info("Loaded plugin: " + assemblyPath + " identity=" + assembly.FullName +
                " symbols=" + File.Exists(pdbPath));

            Type type = assembly.GetType(typeName, false);
            if (type == null)
                throw new TypeLoadException(
                    "未找到类型: " + typeName + "（程序集: " + assembly.FullName + "）");

            MethodInfo method = type.GetMethod(
                methodName,
                BindingFlags.Public | BindingFlags.Static,
                null,
                new[] { typeof(string) },
                null);

            if (method == null)
                throw new MissingMethodException(
                    "未找到入口方法: " + typeName + "." + methodName +
                    "(string)。要求 public static string 方法。");

            if (method.ReturnType != typeof(string))
                throw new InvalidOperationException(
                    "入口方法返回类型必须为 string，实际为: " +
                    method.ReturnType.FullName);

            string returnValue = (string)method.Invoke(
                null, new object[] { context ?? string.Empty });

            sw.Stop();
            DateTime finished = DateTime.Now;

            return new PluginExecResult
            {
                AssemblyPath = assemblyPath,
                TypeName = typeName,
                MethodName = methodName,
                ReturnValue = returnValue,
                StartedAt = started.ToString("o"),
                FinishedAt = finished.ToString("o"),
                ElapsedMs = sw.ElapsedMilliseconds,
                ExecutedOnMainThread = true
            };
        }

        private static Assembly FindLoadedAssembly(AssemblyName identity)
        {
            Assembly[] loaded = AppDomain.CurrentDomain.GetAssemblies();
            for (int i = 0; i < loaded.Length; i++)
            {
                AssemblyName candidate = loaded[i].GetName();
                if (string.Equals(candidate.Name, identity.Name, StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(candidate.Version, identity.Version))
                    return loaded[i];
            }
            return null;
        }

        private static string SafeAssemblyLocation(Assembly assembly)
        {
            try { return Path.GetFullPath(assembly.Location); }
            catch { return "<location unavailable>"; }
        }

        /// <summary>
        /// 注册插件目录并确保 AssemblyResolve 已挂载。
        /// 支持先后加载不同 Build_XXX 目录下的插件及其各自依赖，不再被首次目录锁死。
        /// </summary>
        private static void RegisterPluginDirectory(string pluginDirectory)
        {
            if (string.IsNullOrEmpty(pluginDirectory))
                return;

            lock (ResolveSync)
            {
                _currentPluginDirectory = pluginDirectory;

                bool exists = false;
                for (int i = 0; i < PluginDirectories.Count; i++)
                {
                    if (string.Equals(PluginDirectories[i], pluginDirectory, StringComparison.OrdinalIgnoreCase))
                    {
                        exists = true;
                        break;
                    }
                }
                if (!exists)
                {
                    PluginDirectories.Add(pluginDirectory);
                    AgentLog.Info("Registered plugin directory: " + pluginDirectory);
                }

                if (_resolveHooked)
                    return;

                AppDomain.CurrentDomain.AssemblyResolve += OnAssemblyResolve;
                _resolveHooked = true;
                AgentLog.Info("AssemblyResolve hooked.");
            }
        }

        private static Assembly OnAssemblyResolve(object sender, ResolveEventArgs args)
        {
            string simpleName = new AssemblyName(args.Name).Name;
            if (string.IsNullOrEmpty(simpleName))
                return null;

            List<string> searchDirs = new List<string>();
            lock (ResolveSync)
            {
                if (!string.IsNullOrEmpty(_currentPluginDirectory))
                    searchDirs.Add(_currentPluginDirectory);

                for (int i = PluginDirectories.Count - 1; i >= 0; i--)
                {
                    string dir = PluginDirectories[i];
                    if (!string.Equals(dir, _currentPluginDirectory, StringComparison.OrdinalIgnoreCase))
                        searchDirs.Add(dir);
                }
            }

            string agentDir = Path.GetDirectoryName(typeof(PluginLoader).Assembly.Location);
            if (!string.IsNullOrEmpty(agentDir))
                searchDirs.Add(agentDir);

            searchDirs.Add(AppDomain.CurrentDomain.BaseDirectory);

            for (int i = 0; i < searchDirs.Count; i++)
            {
                string dir = searchDirs[i];
                if (string.IsNullOrEmpty(dir))
                    continue;

                string candidate = Path.Combine(dir, simpleName + ".dll");
                if (File.Exists(candidate))
                {
                    try
                    {
                        return Assembly.LoadFrom(candidate);
                    }
                    catch
                    {
                        // 尝试下一个候选目录。
                    }
                }
            }

            return null;
        }
    }
}
