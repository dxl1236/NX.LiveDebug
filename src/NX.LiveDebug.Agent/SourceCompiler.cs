using System;
using System.CodeDom.Compiler;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using Microsoft.CSharp;
using NX.LiveDebug.Contracts;

namespace NX.LiveDebug.Agent
{
    /// <summary>
    /// 源码级执行（run_source）的运行时编译器。
    ///
    /// 前提已由 nx-ai-bridge selfcheck 在真机 NX 12.0.2 上验证：
    ///   - CodeDom（Microsoft.CSharp.CSharpCodeProvider）在 NX 进程内可用；
    ///   - NXOpen 程序集可从 AppDomain 抓取 Location 作为编译引用；
    ///   - 编译产物可反射执行。
    ///
    /// 本类不引入 nx-ai-bridge 的 WinForms 定时器自泵机制（selfcheck 实测在该机不工作），
    /// 而是复用 NXLiveDebug 自己的 Control.Invoke 主线程调度与插件执行链路。
    /// </summary>
    public static class SourceCompiler
    {
        /// <summary>源码编译失败，携带逐条编译错误供 Host 结构化展示。</summary>
        public class SourceCompileException : Exception
        {
            public string[] Errors { get; private set; }

            public SourceCompileException(string message, string[] errors)
                : base(message)
            {
                Errors = errors ?? new string[0];
            }
        }

        private static readonly object Sync = new object();
        private static List<string> _nxReferences;
        private static string _cacheDir;

        /// <summary>
        /// 编译源码字符串为程序集，并返回约定入口信息。
        /// 调用方需保证运行在 NX UI 主线程（由 NxCommandHandler 调度）。
        /// </summary>
        public static CompiledSource Compile(
            string sourceCode,
            string typeName,
            string methodName)
        {
            if (string.IsNullOrWhiteSpace(sourceCode))
                throw new ArgumentException("sourceCode 不能为空。");

            if (string.IsNullOrEmpty(methodName))
                methodName = "Run";

            string cacheDir = EnsureCacheDir();
            string hash = Hash(sourceCode + "\n" + (typeName ?? "") + "\n" + methodName);
            // 每次执行都用新程序集名：同一 NX 会话内反复 run_source 时，
            // PluginLoader 的"相同身份已加载"保护会拒绝复用同名程序集。
            string assemblyName = "NxLiveDebug.Src_" + hash + "_" + Guid.NewGuid().ToString("N").Substring(0, 8);
            string sourceFile = Path.Combine(cacheDir, assemblyName + ".cs");
            string dll = Path.Combine(cacheDir, assemblyName + ".dll");

            File.WriteAllText(sourceFile, sourceCode, new UTF8Encoding(false));

            List<string> refs = BuildReferences();
            CompilerParameters cp = new CompilerParameters();
            cp.GenerateExecutable = false;
            cp.GenerateInMemory = false;
            cp.IncludeDebugInformation = false;
            cp.TreatWarningsAsErrors = false;
            cp.OutputAssembly = dll;
            cp.TempFiles = new TempFileCollection(cacheDir, false);
            cp.CompilerOptions = "/nowarn:1591,0618,0612";
            foreach (string reference in refs)
                cp.ReferencedAssemblies.Add(reference);

            CompilerResults results;
            try
            {
                using (CodeDomProvider provider = new CSharpCodeProvider())
                    results = provider.CompileAssemblyFromFile(cp, sourceFile);
            }
            catch (Exception ex)
            {
                throw new SourceCompileException(
                    "编译器无法启动: " + ex.GetType().Name + ": " + ex.Message,
                    new[] { ex.Message });
            }

            List<string> errors = new List<string>();
            foreach (CompilerError e in results.Errors)
            {
                if (e.IsWarning)
                    continue;
                errors.Add(
                    Path.GetFileName(e.FileName ?? assemblyName + ".cs") +
                    "(" + e.Line + "," + e.Column + "): error " + e.ErrorNumber + ": " + e.ErrorText);
            }
            if (errors.Count > 0)
            {
                string summary = "源码编译失败: " + errors[0] +
                    (errors.Count > 1 ? "（另有 " + (errors.Count - 1) + " 条错误）" : "");
                AgentLog.Error(summary);
                throw new SourceCompileException(summary, errors.ToArray());
            }

            Assembly assembly = results.CompiledAssembly;
            if (assembly == null)
                throw new SourceCompileException("编译未产生程序集。", new string[0]);

            MethodInfo entry = FindEntry(assembly, typeName, methodName);
            string resolvedType = entry.DeclaringType.FullName;
            string resolvedMethod = entry.Name;

            AgentLog.Info(
                "Source compiled: " + Path.GetFileName(dll) +
                " entry=" + resolvedType + "." + resolvedMethod +
                " refs=" + refs.Count);

            return new CompiledSource
            {
                AssemblyPath = dll,
                TypeName = resolvedType,
                MethodName = resolvedMethod,
                SourceHash = hash,
                AssemblyName = assemblyName
            };
        }

        /// <summary>
        /// 查找约定入口 public static string Method(string)。
        /// 若指定 typeName 则只在该类型内查找；否则扫描全部类型。
        /// </summary>
        private static MethodInfo FindEntry(Assembly assembly, string typeName, string methodName)
        {
            Type[] types;
            if (!string.IsNullOrEmpty(typeName))
            {
                Type only = assembly.GetType(typeName, false);
                types = only == null ? new Type[0] : new[] { only };
                if (only == null)
                    throw new SourceCompileException(
                        "未找到类型: " + typeName + "。请检查源码中的命名空间与类名。",
                        new string[0]);
            }
            else
            {
                try { types = assembly.GetTypes(); }
                catch (ReflectionTypeLoadException ex)
                {
                    types = ex.Types;
                }
            }

            MethodInfo found = null;
            if (types != null)
            {
                foreach (Type t in types)
                {
                    if (t == null)
                        continue;
                    MethodInfo m = t.GetMethod(
                        methodName,
                        BindingFlags.Public | BindingFlags.Static,
                        null,
                        new[] { typeof(string) },
                        null);
                    if (m == null || m.ReturnType != typeof(string))
                        continue;
                    if (found != null)
                        throw new SourceCompileException(
                            "存在多个匹配的入口 " + methodName + "(string)，请用 typeName 明确指定类型。",
                            new string[0]);
                    found = m;
                }
            }

            if (found == null)
                throw new SourceCompileException(
                    "未找到入口 public static string " + methodName + "(string)。" +
                    "源码需提供该签名（可自由读取 context JSON 字符串）。",
                    new string[0]);

            return found;
        }

        /// <summary>
        /// 收集编译引用：基础 BCL + 已加载的 NXOpen 系列 + 当前 Contracts
        /// （使源码可用 AgentTrace 埋点，与预编译插件共享同一 Contracts 实例）。
        /// </summary>
        private static List<string> BuildReferences()
        {
            List<string> refs = new List<string>();
            AddDistinct(refs, "System.dll");
            AddDistinct(refs, "System.Core.dll");
            AddDistinct(refs, "System.Windows.Forms.dll");
            AddDistinct(refs, "System.Drawing.dll");
            AddDistinct(refs, "System.Xml.dll");
            AddDistinct(refs, "System.Data.dll");

            foreach (string path in NxReferences())
                AddDistinct(refs, path);

            // 源码里 using NX.LiveDebug.Contracts; 时需要的引用。
            try
            {
                string contracts = typeof(AgentTrace).Assembly.Location;
                if (!string.IsNullOrEmpty(contracts))
                    AddDistinct(refs, contracts);
            }
            catch (Exception)
            {
                // 动态程序集无 Location 时忽略，源码可退化为不引用 Contracts。
            }

            // 若运行的是 netstandard2.0 版 Contracts，System.Object 等基础类型
            // 定义在 netstandard facade 中；CodeDom 用 .NET Framework csc 编译源码时
            // 必须显式引用该 facade，否则报 CS0012（"System.Object 在未被引用的程序集中定义"）。
            // 从已加载程序集兜底查找：netstandard2.0 Contracts 能被加载，则说明
            // netstandard.dll 必在 NX 探测路径内且已加载。net462 版 Contracts 不依赖
            // facade，此步为无害空操作。
            try
            {
                foreach (Assembly asm in AppDomain.CurrentDomain.GetAssemblies())
                {
                    if (string.Equals(asm.GetName().Name, "netstandard",
                            StringComparison.OrdinalIgnoreCase)
                        && !string.IsNullOrEmpty(asm.Location))
                    {
                        AddDistinct(refs, asm.Location);
                        break;
                    }
                }
            }
            catch (Exception)
            {
                // facade 查找失败不影响 net462 主路径。
            }

            return refs;
        }

        private static void AddDistinct(List<string> list, string path)
        {
            if (!string.IsNullOrEmpty(path) && !list.Contains(path))
                list.Add(path);
        }

        /// <summary>NX 进程内已加载的 NXOpen 系列程序集 Location（selfcheck 证实可取）。</summary>
        private static List<string> NxReferences()
        {
            lock (Sync)
            {
                if (_nxReferences != null)
                    return _nxReferences;

                foreach (string name in new[] { "NXOpen", "NXOpen.UF", "NXOpen.Utilities", "NXOpenUI" })
                {
                    try { Assembly.Load(name); }
                    catch (Exception) { }
                }

                List<string> found = new List<string>();
                foreach (Assembly asm in AppDomain.CurrentDomain.GetAssemblies())
                {
                    try
                    {
                        string n = asm.GetName().Name;
                        if (n != null && n.StartsWith("NXOpen", StringComparison.OrdinalIgnoreCase)
                            && !string.IsNullOrEmpty(asm.Location) && !found.Contains(asm.Location))
                            found.Add(asm.Location);
                    }
                    catch (Exception) { }
                }
                // NX often resolves NXOpen lazily, so it may not yet appear in
                // GetAssemblies() when the first run_source request arrives.
                // Resolve the managed API folder from NX environment and the
                // standard installation layout, then add the assemblies directly.
                string[] managedDirs = new[] {
                    Path.Combine(Environment.GetEnvironmentVariable("UGII_BASE_DIR") ?? string.Empty, "managed"),
                    Path.Combine(Environment.GetEnvironmentVariable("UGII_BASE_DIR") ?? string.Empty, "NXBIN", "managed"),
                    @"E:\Program Files\Siemens\NX 12.0\NXBIN\managed"
                };
                foreach (string dir in managedDirs)
                    foreach (string name in new[] { "NXOpen.dll", "NXOpen.UF.dll", "NXOpen.Utilities.dll", "NXOpenUI.dll" })
                    {
                        string candidate = Path.Combine(dir, name);
                        if (File.Exists(candidate)) AddDistinct(found, candidate);
                    }
                _nxReferences = found;
                return found;
            }
        }

        private static string EnsureCacheDir()
        {
            if (_cacheDir != null)
                return _cacheDir;

            string agentDir = Path.GetDirectoryName(typeof(SourceCompiler).Assembly.Location);
            if (string.IsNullOrEmpty(agentDir))
                agentDir = AppDomain.CurrentDomain.BaseDirectory;
            _cacheDir = Path.Combine(agentDir, "SourceCache");
            if (!Directory.Exists(_cacheDir))
                Directory.CreateDirectory(_cacheDir);
            return _cacheDir;
        }

        private static string Hash(string text)
        {
            using (MD5 md5 = MD5.Create())
            {
                byte[] bytes = md5.ComputeHash(Encoding.UTF8.GetBytes(text));
                StringBuilder sb = new StringBuilder();
                for (int i = 0; i < 6; i++)
                    sb.Append(bytes[i].ToString("x2"));
                return sb.ToString();
            }
        }

        /// <summary>编译产物定位信息，交给 PluginExecutor 按既有链路执行。</summary>
        public class CompiledSource
        {
            public string AssemblyPath { get; set; }
            public string TypeName { get; set; }
            public string MethodName { get; set; }
            public string SourceHash { get; set; }
            public string AssemblyName { get; set; }
        }
    }
}
