using System.Runtime.Serialization;

namespace NX.LiveDebug.Contracts
{
    /// <summary>
    /// Host -> Agent 的请求信封。
    /// JSON 字段名使用 camelCase，由 DataMember(Name) 与
    /// Host 侧 JsonNamingPolicy.CamelCase 共同保证两端一致。
    /// </summary>
    [DataContract]
    public class NxRequest
    {
        [DataMember(Name = "requestId")]
        public string RequestId { get; set; }

        [DataMember(Name = "command")]
        public string Command { get; set; }

        [DataMember(Name = "payload")]
        public NxRequestPayload Payload { get; set; }
    }

    /// <summary>
    /// 请求负载。第一阶段仅 probe/get_status/get_part_state，
    /// 其余字段为第二阶段 load_and_run 预留，当前可为空。
    /// </summary>
    [DataContract]
    public class NxRequestPayload
    {
        [DataMember(Name = "assemblyPath")]
        public string AssemblyPath { get; set; }

        [DataMember(Name = "typeName")]
        public string TypeName { get; set; }

        [DataMember(Name = "methodName")]
        public string MethodName { get; set; }

        [DataMember(Name = "context")]
        public string Context { get; set; }

        /// <summary>
        /// run_source 命令使用：要在 NX 进程内即时编译并执行的 C# 源码字符串。
        /// 源码需提供 public static string Run(string jsonContext)（或由 typeName/methodName 指定）。
        /// 与 assemblyPath 二选一：run_source 走源码编译，load_and_run 走已编译 DLL。
        /// </summary>
        [DataMember(Name = "sourceCode")]
        public string SourceCode { get; set; }
    }
}
