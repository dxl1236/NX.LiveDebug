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
        /// 请求 NX 在进程终止时卸载常驻 Agent。
        /// 已在 NX12.0.2 的 NXOpen.xml 中核实该枚举值存在。
        /// </summary>
        public static int GetUnloadOption(string arg)
        {
            return (int)Session.LibraryUnloadOption.AtTermination;
        }
    }
}
