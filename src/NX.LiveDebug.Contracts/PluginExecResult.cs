using System.Runtime.Serialization;

namespace NX.LiveDebug.Contracts
{
    /// <summary>
    /// 插件执行结果。由反射调用统一入口后封装。
    /// </summary>
    [DataContract]
    public class PluginExecResult
    {
        [DataMember(Name = "assemblyPath")]
        public string AssemblyPath { get; set; }

        [DataMember(Name = "typeName")]
        public string TypeName { get; set; }

        [DataMember(Name = "methodName")]
        public string MethodName { get; set; }

        /// <summary>统一入口返回的原始字符串（通常是 JSON）。</summary>
        [DataMember(Name = "returnValue")]
        public string ReturnValue { get; set; }

        [DataMember(Name = "startedAt")]
        public string StartedAt { get; set; }

        [DataMember(Name = "finishedAt")]
        public string FinishedAt { get; set; }

        [DataMember(Name = "elapsedMs")]
        public long ElapsedMs { get; set; }

        [DataMember(Name = "executedOnMainThread")]
        public bool ExecutedOnMainThread { get; set; }

        /// <summary>
        /// 插件执行期间通过 AgentTrace.Emit 记录的轨迹。
        /// 用于在不附加 VS 调试器的情况下还原中间执行位置与变量值。
        /// </summary>
        [DataMember(Name = "trace")]
        public TraceEvent[] Trace { get; set; }
    }
}
