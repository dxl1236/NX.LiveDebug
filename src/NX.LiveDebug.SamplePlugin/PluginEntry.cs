using System;
using System.Text;
using NX.LiveDebug.Contracts;
using NXOpen;
using NXOpen.Features;

namespace NX.LiveDebug.SamplePlugin
{
    /// <summary>
    /// 示例测试插件统一入口。
    ///
    /// 约定入口：public static string Run(string jsonContext)
    /// 由 NX.LiveDebug.Agent 在 NX UI 主线程通过反射调用。
    ///
    /// 默认执行只读自检（不修改模型）；仅当 context 中 mode=create_block
    /// 且 confirm=true 时才创建测试块，避免误改用户模型。
    /// </summary>
    public static class PluginEntry
    {
        public static string Run(string jsonContext)
        {
            string mode = ReadString(jsonContext, "mode", "probe");
            string confirm = ReadString(jsonContext, "confirm", "false");

            // 埋点示范：记录入口参数，替代断点处"查看入参"的操作。
            AgentTrace.Emit("entry", "Run entered",
                "mode", mode,
                "confirm", confirm,
                "capturing", AgentTrace.IsCapturing.ToString());

            try
            {
                if (string.Equals(mode, "create_block", StringComparison.OrdinalIgnoreCase)
                    && string.Equals(confirm, "true", StringComparison.OrdinalIgnoreCase))
                {
                    return CreateBlockTest();
                }

                // 异常链路验证：插件内部主动抛异常，由本方法捕获并结构化返回。
                // 用于验证 returnValue.errorType/message 与 Agent 侧的正常返回。
                if (string.Equals(mode, "throw_test", StringComparison.OrdinalIgnoreCase))
                {
                    AgentTrace.Emit("error", "about to throw expected exception",
                        "type", "System.InvalidOperationException");
                    throw new InvalidOperationException("throw_test: 插件内部预期异常");
                }

                // 协作式取消验证：有限循环中轮询取消标志，被取消时安全退出。
                // 用于在不阻塞 NX 的前提下验证 cancel 命令能并发送达长任务。
                if (string.Equals(mode, "cancel_probe", StringComparison.OrdinalIgnoreCase))
                {
                    return CancelProbe(jsonContext);
                }

                return ProbeOnly();
            }
            catch (Exception ex)
            {
                return BuildError(ex);
            }
        }

        /// <summary>
        /// 异常穿透验证入口：不捕获异常，使其经反射调用穿透到 Agent。
        /// 用于验证 response.Error.type/stackTrace/innerType、_lastError 记录，
        /// 以及 Agent 捕获异常后仍能继续服务（不崩溃）。
        /// 签名与统一入口一致（public static string (string)）。
        /// </summary>
        public static string ThrowUnhandled(string jsonContext)
        {
            throw new ApplicationException(
                "ThrowUnhandled: 用于验证 Agent 异常链路的预期异常");
        }

        /// <summary>
        /// 标准 NX Open 入口，演示两种入口在同一程序集共存。
        /// 供 NX 原生 Ctrl+U 机制调用；与 Agent 反射入口互不影响。
        /// </summary>
        public static void Main(string[] args)
        {
            string result = Run("{\"mode\":\"probe\"}");
            Session.GetSession().LogFile.WriteLine(
                "NX.LiveDebug.SamplePlugin.Main: " + result);
        }

        public static int GetUnloadOption(string arg)
        {
            return (int)Session.LibraryUnloadOption.Immediately;
        }

        /// <summary>
        /// 协作式取消验证：在有限循环中轮询取消标志，被取消时安全退出。
        /// 不调用任何 NXOpen API，仅演示取消链路（可在任意会话安全运行）。
        /// </summary>
        private static string CancelProbe(string jsonContext)
        {
            int iterations;
            int sleepMs;
            if (!int.TryParse(ReadString(jsonContext, "iterations", "20"), out iterations))
                iterations = 20;
            if (!int.TryParse(ReadString(jsonContext, "sleepMs", "150"), out sleepMs))
                sleepMs = 150;
            if (iterations < 1) iterations = 1;
            if (iterations > 1000) iterations = 1000;
            if (sleepMs < 0) sleepMs = 0;
            if (sleepMs > 5000) sleepMs = 5000;

            AgentTrace.Emit("cancel", "cancel_probe started",
                "iterations", iterations.ToString(),
                "sleepMs", sleepMs.ToString());

            int completed = 0;
            bool cancelled = false;
            for (int i = 1; i <= iterations; i++)
            {
                if (AgentCancellation.IsRequested)
                {
                    cancelled = true;
                    break;
                }
                if (sleepMs > 0)
                    System.Threading.Thread.Sleep(sleepMs);
                completed = i;
                if (i % 5 == 0 || i == 1)
                    AgentTrace.Emit("cancel", "iteration", "i", i.ToString());
            }

            AgentTrace.Emit("cancel", "cancel_probe finished",
                "completed", completed.ToString(),
                "cancelled", cancelled.ToString());

            return "{\"success\":true,\"mode\":\"cancel_probe\"," +
                   "\"completed\":" + completed + "," +
                   "\"cancelled\":" + (cancelled ? "true" : "false") + "}";
        }

        /// <summary>
        /// 只读自检：读取 NX 会话与当前工作部件状态。
        /// </summary>
        private static string ProbeOnly()
        {
            Session session = Session.GetSession();
            Part workPart = session.Parts.Work;

            AgentTrace.Emit("probe", "session acquired",
                "hasWorkPart", (workPart != null).ToString());

            StringBuilder json = new StringBuilder();
            json.Append("{");
            json.Append("\"success\":true,");
            json.Append("\"mode\":\"probe\",");
            json.Append("\"workPart\":").Append(JsonString(
                workPart == null ? null : workPart.Leaf)).Append(",");
            json.Append("\"bodyCount\":").Append(
                workPart == null ? 0 : workPart.Bodies.ToArray().Length).Append(",");
            json.Append("\"featureCount\":").Append(
                workPart == null ? 0 : CountFeatures(workPart)).Append(",");
            json.Append("\"nxAssemblyVersion\":").Append(JsonString(
                typeof(Session).Assembly.GetName().Version.ToString()));
            json.Append("}");

            AgentTrace.Emit("probe", "probe result built",
                "bodyCount", (workPart == null ? 0 : workPart.Bodies.ToArray().Length).ToString());

            return json.ToString();
        }

        /// <summary>
        /// 建模测试：创建一个 10x20x30 的块。仅在显式确认时调用。
        /// API 均在本机 NXOpen.xml 核实：
        ///   BasePart.Features -> FeatureCollection.CreateBlockFeatureBuilder(Feature)
        ///   BlockFeatureBuilder.SetOriginAndLengths(Point3d,string,string,string)
        ///   Builder.Commit() / Builder.Destroy()
        /// </summary>
        private static string CreateBlockTest()
        {
            Session session = Session.GetSession();
            Part workPart = session.Parts.Work;

            if (workPart == null)
                return "{\"success\":false,\"message\":\"没有工作部件。\"}";

            int bodyCountBefore = workPart.Bodies.ToArray().Length;
            int featureCountBefore = CountFeatures(workPart);
            AgentTrace.Emit("block", "before create",
                "bodyCount", bodyCountBefore.ToString(),
                "featureCount", featureCountBefore.ToString());

            // 建块前设可见撤销标记，测试完成后可用 Host 的 undo 命令
            // （Session.UndoToLastVisibleMark）恢复用户模型，不留下几何改动。
            session.SetUndoMark(Session.MarkVisibility.Visible, "NXLiveDebug_TestMark");

            BlockFeatureBuilder builder =
                workPart.Features.CreateBlockFeatureBuilder(null);

            try
            {
                builder.SetOriginAndLengths(
                    new Point3d(0.0, 0.0, 0.0), "10.0", "20.0", "30.0");
                AgentTrace.Emit("block", "builder configured",
                    "origin", "0,0,0",
                    "lengths", "10,20,30");

                NXObject committed = builder.Commit();

                Feature feature = committed as Feature;

                AgentTrace.Emit("block", "builder committed",
                    "featureName", feature == null ? "<null>" : feature.Name,
                    "bodyCountAfter", workPart.Bodies.ToArray().Length.ToString());

                StringBuilder json = new StringBuilder();
                json.Append("{");
                json.Append("\"success\":true,");
                json.Append("\"mode\":\"create_block\",");
                json.Append("\"featureName\":").Append(JsonString(
                    feature == null ? null : feature.Name)).Append(",");
                json.Append("\"bodyCount\":").Append(
                    workPart.Bodies.ToArray().Length);
                json.Append("}");

                return json.ToString();
            }
            finally
            {
                builder.Destroy();
            }
        }

        private static int CountFeatures(Part part)
        {
            try
            {
                return part.Features.ToArray().Length;
            }
            catch
            {
                return 0;
            }
        }

        private static string ReadString(string json, string key, string defaultValue)
        {
            if (string.IsNullOrEmpty(json))
                return defaultValue;

            // 简易 JSON 标量读取，避免引入额外依赖。
            string pattern = "\"" + key + "\"";
            int idx = json.IndexOf(pattern, StringComparison.Ordinal);
            if (idx < 0)
                return defaultValue;

            int colon = json.IndexOf(':', idx + pattern.Length);
            if (colon < 0)
                return defaultValue;

            int start = colon + 1;
            while (start < json.Length && char.IsWhiteSpace(json[start]))
                start++;

            if (start >= json.Length)
                return defaultValue;

            if (json[start] == '"')
            {
                int end = json.IndexOf('"', start + 1);
                if (end < 0)
                    return defaultValue;
                return json.Substring(start + 1, end - start - 1);
            }

            int comma = json.IndexOf(',', start);
            if (comma < 0)
                comma = json.Length;
            return json.Substring(start, comma - start).Trim();
        }

        private static string JsonString(string value)
        {
            if (value == null)
                return "null";

            return "\"" + value.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";
        }

        private static string BuildError(Exception ex)
        {
            Exception real = ex;
            if (ex is System.Reflection.TargetInvocationException
                && ex.InnerException != null)
                real = ex.InnerException;

            StringBuilder json = new StringBuilder();
            json.Append("{");
            json.Append("\"success\":false,");
            json.Append("\"errorType\":").Append(JsonString(real.GetType().FullName)).Append(",");
            json.Append("\"message\":").Append(JsonString(real.Message));
            json.Append("}");

            return json.ToString();
        }
    }
}
