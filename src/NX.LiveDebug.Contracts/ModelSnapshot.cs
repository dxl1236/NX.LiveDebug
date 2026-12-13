using System.Runtime.Serialization;

namespace NX.LiveDebug.Contracts
{
    /// <summary>
    /// 模型快照。具体字段按 NX12.0.2 实际可用 API 逐步填充，
    /// 第一阶段仅保证 PartName 可用，其余为 0 / 空值。
    /// </summary>
    [DataContract]
    public class ModelSnapshot
    {
        [DataMember(Name = "partName")]
        public string PartName { get; set; }

        [DataMember(Name = "partFullPath")]
        public string PartFullPath { get; set; }

        [DataMember(Name = "bodyCount")]
        public int BodyCount { get; set; }

        [DataMember(Name = "solidBodyCount")]
        public int SolidBodyCount { get; set; }

        [DataMember(Name = "sheetBodyCount")]
        public int SheetBodyCount { get; set; }

        [DataMember(Name = "featureCount")]
        public int FeatureCount { get; set; }

        [DataMember(Name = "objectCount")]
        public int ObjectCount { get; set; }

        [DataMember(Name = "timestamp")]
        public string Timestamp { get; set; }
    }
}
