using System;
using System.Threading;
using NXOpen;

namespace NX.LiveDebug.Agent
{
    /// <summary>
    /// NX 进程内常驻 Agent 入口。
    /// </summary>
    public class AgentEntry
    {
        private static int _started;

        public static void Main(string[] args)
        {
            if (Interlocked.CompareExchange(ref _started, 1, 0) != 0)
                return;

            try
            {
                // 必须在 NX 插件入口线程（UI 线程）调用。
                NxMainThreadDispatcher.Initialize();

                AgentPipeServer.Start();

                AgentLog.Info(
                    "NX.LiveDebug.Agent started. Pipe=" +
                    AgentPipeServer.PipeName +
                    " OwnerThread=" +
                    NxMainThreadDispatcher.OwnerThreadId);
            }
            catch (Exception ex)
            {
                AgentLog.Error("Agent startup failed: " + ex);
                throw;
            }
        }

        /// <summary>
        /// NX 启动自动加载入口：DLL 位于 UGII_USER_DIR（或 UGII_CUSTOM_DIRECTORY_FILE 指定目录）下的
        /// startup 目录，或被 USER_STARTUP 环境变量指向完整路径时，NX 启动阶段调用此方法。
        /// NX Open 约定的 .NET 启动入口签名为 public static int Startup()。
        /// 启动阶段仅拉起管道服务（不访问部件几何），后续请求仍由主线程调度器执行。
        /// </summary>
        public static int Startup()
        {
            try
            {
                Main(new string[0]);
                return 0;
            }
            catch (Exception ex)
            {
                AgentLog.Error("Agent Startup entry failed: " + ex);
                return 1;
            }
        }

        /// <summary>
        /// 请求 NX 在进程终止时卸载常驻 Agent。
        /// 已在 NX12.0.2 的 NXOpen.xml 中核实该枚举值存在。
        /// </summary>
        public static int GetUnloadOption(string arg)
        {
            return (int)Session.LibraryUnloadOption.AtTermination;
        }
    }
}
