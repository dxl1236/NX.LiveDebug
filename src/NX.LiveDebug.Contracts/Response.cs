using System.Runtime.Serialization;

namespace NX.LiveDebug.Contracts
{
    /// <summary>
    /// Agent -> Host 的响应信封。
    /// </summary>
    [DataContract]
    public class NxResponse
    {
        [DataMember(Name = "requestId")]
        public string RequestId { get; set; }

        [DataMember(Name = "success")]
        public bool Success { get; set; }

        [DataMember(Name = "data")]
        public NxResponseData Data { get; set; }

        [DataMember(Name = "error")]
        public NxErrorInfo Error { get; set; }
    }

    /// <summary>
    /// 响应数据。采用超集结构，不同命令填充不同字段，
    /// 使第一阶段协议保持单一、可序列化类型。
    /// </summary>
    [DataContract]
    public class NxResponseData
    {
        [DataMember(Name = "command")]
        public string Command { get; set; }

        [DataMember(Name = "pid")]
        public int Pid { get; set; }

        [DataMember(Name = "pipeName")]
        public string PipeName { get; set; }

        [DataMember(Name = "nxVersion")]
        public string NxVersion { get; set; }

        [DataMember(Name = "nxInstallPath")]
        public string NxInstallPath { get; set; }

        [DataMember(Name = "workPart")]
        public string WorkPart { get; set; }

        [DataMember(Name = "workPartFullPath")]
        public string WorkPartFullPath { get; set; }

        [DataMember(Name = "displayPart")]
        public string DisplayPart { get; set; }

        [DataMember(Name = "selectedObjectCount")]
        public int SelectedObjectCount { get; set; }

        [DataMember(Name = "bodyCount")]
        public int BodyCount { get; set; }

        [DataMember(Name = "featureCount")]
        public int FeatureCount { get; set; }

        [DataMember(Name = "snapshot")]
        public ModelSnapshot Snapshot { get; set; }

        [DataMember(Name = "beforeSnapshot")]
        public ModelSnapshot BeforeSnapshot { get; set; }

        [DataMember(Name = "afterSnapshot")]
        public ModelSnapshot AfterSnapshot { get; set; }

        [DataMember(Name = "result")]
        public PluginExecResult Result { get; set; }

        /// <summary>
        /// 本次命令执行期间采集到的轨迹。成功与失败路径均会填充，
        /// 使宿主侧无需 VS 调试器也能还原插件内部执行位置与变量值。
        /// </summary>
        [DataMember(Name = "trace")]
        public TraceEvent[] Trace { get; set; }

        [DataMember(Name = "message")]
        public string Message { get; set; }
    }

    [DataContract]
    public class NxErrorInfo
    {
        [DataMember(Name = "type")]
        public string Type { get; set; }

        [DataMember(Name = "message")]
        public string Message { get; set; }

        [DataMember(Name = "stackTrace")]
        public string StackTrace { get; set; }

        [DataMember(Name = "innerType")]
        public string InnerType { get; set; }

        [DataMember(Name = "innerMessage")]
        public string InnerMessage { get; set; }
    }
}
