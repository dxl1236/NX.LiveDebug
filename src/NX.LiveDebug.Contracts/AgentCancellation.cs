using System;
using System.Threading;

namespace NX.LiveDebug.Contracts
{
    /// <summary>
    /// 协作式取消标志。运行于 NX 进程内，与 Agent / 插件共享 Contracts 程序集实例。
    ///
    /// 背景：NXOpen 调用必须在 NX UI 主线程同步执行，无法安全地从外部线程强杀
    /// 正在进行的 NXOpen 操作（可能导致模型状态不一致）。因此取消采用"协作式"：
    /// Agent 收到 cancel 命令后设置标志；长耗时插件在循环里轮询本类，
    /// 自行决定何时安全退出（例如在一个可见撤销标记之后）。
    ///
    /// 用法（插件侧）：
    ///   if (AgentCancellation.IsRequested) { /* 清理并 return */ }
    ///   AgentCancellation.ThrowIfRequested();  // 抛 OperationCanceledException
    ///
    /// 线程安全、失败静默，不引用 NXOpen。
    /// </summary>
    public static class AgentCancellation
    {
        private static int _requested;

        /// <summary>当前是否已请求取消。</summary>
        public static bool IsRequested
        {
            get { return Interlocked.CompareExchange(ref _requested, 0, 0) != 0; }
        }

        /// <summary>请求取消。下一次插件轮询会观察到。</summary>
        public static void Request()
        {
            Interlocked.Exchange(ref _requested, 1);
        }

        /// <summary>清除取消标志。每次插件执行开始时由 PluginExecutor 调用。</summary>
        public static void Reset()
        {
            Interlocked.Exchange(ref _requested, 0);
        }

        /// <summary>若已请求取消则抛出 OperationCanceledException。</summary>
        public static void ThrowIfRequested()
        {
            if (IsRequested)
                throw new OperationCanceledException("插件执行已被 cancel 命令取消。");
        }
    }
}
