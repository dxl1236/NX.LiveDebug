using System;
using System.Reflection;
using System.Runtime.ExceptionServices;
using NX.LiveDebug.Contracts;

namespace NX.LiveDebug.Agent
{
    /// <summary>
    /// 执行编排：在 NX UI 主线程捕获执行前模型快照、加载（或即时编译）并反射调用入口、
    /// 捕获执行后快照。所有 NX API 访问都发生在主线程。
    ///
    /// 执行期间开启 AgentTrace 采集窗口；无论成功或失败，轨迹都会随响应返回，
    /// 替代断点调试中"看变量、看执行到哪一步"的主要用途。
    ///
    /// 两条入口共用同一执行链路：
    ///   - Run：加载已编译 DLL（load_and_run / run_plugin）
    ///   - RunSource：CodeDom 即时编译源码字符串（run_source）
    /// </summary>
    public static class PluginExecutor
    {
        /// <summary>最近一次执行的轨迹，用于异常路径把它带回响应。</summary>
        private static TraceEvent[] _lastTrace = new TraceEvent[0];

        public static TraceEvent[] LastTrace
        {
            get { return _lastTrace; }
        }

        /// <summary>
        /// 在 NX UI 主线程执行已编译插件。调用方需经 NxMainThreadDispatcher 调度。
        /// </summary>
        public static NxResponseData Run(NxRequestPayload payload)
        {
            if (payload == null)
                throw new ArgumentException("payload 不能为空。");

            return Execute(
                payload.AssemblyPath,
                payload.TypeName,
                payload.MethodName,
                payload.Context,
                null);
        }

        /// <summary>
        /// 在 NX UI 主线程即时编译源码并执行。调用方需经 NxMainThreadDispatcher 调度。
        /// 编译错误以 SourceCompiler.SourceCompileException 抛出，由命令层结构化封装；
        /// 编译失败发生在快照/轨迹采集之前，不污染执行状态。
        /// </summary>
        public static NxResponseData RunSource(NxRequestPayload payload)
        {
            if (payload == null)
                throw new ArgumentException("payload 不能为空。");

            // 编译发生在快照/轨迹采集之前，编译失败需在异常路径清空残留轨迹。
            SourceCompiler.CompiledSource compiled;
            try
            {
                compiled = SourceCompiler.Compile(
                    payload.SourceCode,
                    payload.TypeName,
                    payload.MethodName);
            }
            catch
            {
                // 清空上一次执行残留的轨迹：命令层异常路径会取回 LastTrace 填入响应，
                // 若不清空，编译失败的响应会显示上一条请求的埋点。
                _lastTrace = new TraceEvent[0];
                throw;
            }

            NxResponseData data = Execute(
                compiled.AssemblyPath,
                compiled.TypeName,
                compiled.MethodName,
                payload.Context,
                compiled.SourceHash);

            return data;
        }

        /// <summary>
        /// 完整执行时序：清零取消标志 → 前快照 → 采集轨迹 → 反射调用 → 后快照 → 封装。
        /// 成功路径返回完整 data；异常由命令层捕获，轨迹经 LastTrace 取回。
        /// </summary>
        private static NxResponseData Execute(
            string assemblyPath,
            string typeName,
            string methodName,
            string context,
            string sourceHash)
        {
            NxResponseData data = new NxResponseData();

            // 每次执行清零取消标志，避免上一次的 cancel 影响本次。
            AgentCancellation.Reset();

            // 执行前快照。
            data.BeforeSnapshot = ModelInspector.Capture();
            AgentLog.SnapshotSummary("before", data.BeforeSnapshot);

            PluginExecResult result;
            AgentTrace.BeginCapture();
            try
            {
                result = InvokeCompiled(assemblyPath, typeName, methodName, context);
            }
            finally
            {
                // 成功与异常路径都取回轨迹；早于异常向上传播执行。
                _lastTrace = AgentTrace.EndCapture();
                data.Trace = _lastTrace;
                // 轨迹既随响应返回，也落盘供 get_logs 取回，两条路径互为备份。
                AgentLog.TraceEvents(_lastTrace);
            }

            // 执行后快照。
            data.AfterSnapshot = ModelInspector.Capture();
            AgentLog.SnapshotSummary("after", data.AfterSnapshot);

            data.Result = result;
            if (result != null)
                result.Trace = _lastTrace;

            if (!string.IsNullOrEmpty(sourceHash))
                data.Message = "sourceHash=" + sourceHash;

            AgentLog.Info(
                "Executed: " + result.AssemblyPath +
                " " + result.TypeName + "." + result.MethodName +
                " elapsed=" + result.ElapsedMs + "ms" +
                " traceEvents=" + _lastTrace.Length);

            return data;
        }

        /// <summary>
        /// 加载程序集并反射调用入口。异常经 Unwrap 保留内层堆栈后重新抛出，由命令层捕获。
        /// </summary>
        private static PluginExecResult InvokeCompiled(
            string assemblyPath,
            string typeName,
            string methodName,
            string context)
        {
            try
            {
                return PluginLoader.LoadAndInvoke(
                    assemblyPath,
                    typeName,
                    methodName,
                    context);
            }
            catch (Exception ex)
            {
                // 反射调用异常被包装在 TargetInvocationException 中，
                // 使用 ExceptionDispatchInfo 保留内层异常的原始堆栈信息。
                Exception real = Unwrap(ex);
                ExceptionDispatchInfo.Capture(real).Throw();
                throw; // 编译器控制流占位，不会执行到这里。
            }
        }

        private static Exception Unwrap(Exception ex)
        {
            if (ex == null)
                return new InvalidOperationException("Unknown plugin error.");

            if (ex is TargetInvocationException && ex.InnerException != null)
                return ex.InnerException;

            return ex;
        }
    }
}
