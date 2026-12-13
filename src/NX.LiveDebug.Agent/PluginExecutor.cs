using System;
using System.Reflection;
using System.Runtime.ExceptionServices;
using NX.LiveDebug.Contracts;

namespace NX.LiveDebug.Agent
{
    /// <summary>
    /// 插件执行编排：在 NX UI 主线程捕获执行前模型快照、加载并反射调用插件、
    /// 捕获执行后快照。所有 NX API 访问都发生在主线程。
    /// </summary>
    public static class PluginExecutor
    {
        /// <summary>
        /// 在 NX UI 主线程执行。调用方需经 NxMainThreadDispatcher 调度。
        /// </summary>
        public static NxResponseData Run(NxRequestPayload payload)
        {
            if (payload == null)
                throw new ArgumentException("payload 不能为空。");

            NxResponseData data = new NxResponseData();

            // 执行前快照。
            data.BeforeSnapshot = ModelInspector.Capture();

            PluginExecResult result;
            try
            {
                result = PluginLoader.LoadAndInvoke(
                    payload.AssemblyPath,
                    payload.TypeName,
                    payload.MethodName,
                    payload.Context);
            }
            catch (Exception ex)
            {
                // 反射调用异常被包装在 TargetInvocationException 中，
                // 使用 ExceptionDispatchInfo 保留内层异常的原始堆栈信息。
                Exception real = Unwrap(ex);
                ExceptionDispatchInfo.Capture(real).Throw();
                throw; // 编译器控制流占位，不会执行到这里。
            }

            // 执行后快照。
            data.AfterSnapshot = ModelInspector.Capture();
            data.Result = result;

            AgentLog.Info(
                "Plugin executed: " + result.AssemblyPath +
                " " + result.TypeName + "." + result.MethodName +
                " elapsed=" + result.ElapsedMs + "ms");

            return data;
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
