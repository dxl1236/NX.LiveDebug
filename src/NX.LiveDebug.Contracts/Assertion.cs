using System.Collections.Generic;
using System.Runtime.Serialization;

namespace NX.LiveDebug.Contracts
{
    /// <summary>
    /// 断言规则。由调用方（Host / Codex / MCP）随 exec 请求传入，
    /// 在快照返回后由断言引擎比较 before/after。
    /// 所有字段为可选；未指定的规则不参与判定。
    /// </summary>
    [DataContract]
    public class AssertionRule
    {
        // 断言目标字段：bodyCount / featureCount / partName。
        [DataMember(Name = "field")]
        public string Field { get; set; }

        // 比较操作：eq / ne / gt / gte / lt / lte / delta。
        // delta 表示 after - before 与 Expected 比较。
        [DataMember(Name = "op")]
        public string Op { get; set; }

        // 期望值（数值字段用；delta 时为期望增量）。
        [DataMember(Name = "expected")]
        public int Expected { get; set; }

        // 期望字符串（partName 等字符串字段用）。
        [DataMember(Name = "expectedString")]
        public string ExpectedString { get; set; }

        // 描述，便于报告阅读。
        [DataMember(Name = "description")]
        public string Description { get; set; }
    }

    /// <summary>
    /// 单条断言结果。
    /// </summary>
    [DataContract]
    public class AssertionResult
    {
        [DataMember(Name = "field")]
        public string Field { get; set; }

        [DataMember(Name = "op")]
        public string Op { get; set; }

        [DataMember(Name = "description")]
        public string Description { get; set; }

        [DataMember(Name = "passed")]
        public bool Passed { get; set; }

        [DataMember(Name = "actualBefore")]
        public string ActualBefore { get; set; }

        [DataMember(Name = "actualAfter")]
        public string ActualAfter { get; set; }

        [DataMember(Name = "message")]
        public string Message { get; set; }
    }

    /// <summary>
    /// 断言报告：汇总所有规则结果。
    /// </summary>
    [DataContract]
    public class AssertionReport
    {
        [DataMember(Name = "passed")]
        public bool Passed { get; set; }

        [DataMember(Name = "total")]
        public int Total { get; set; }

        [DataMember(Name = "passedCount")]
        public int PassedCount { get; set; }

        [DataMember(Name = "failedCount")]
        public int FailedCount { get; set; }

        [DataMember(Name = "results")]
        public List<AssertionResult> Results { get; set; }
    }
}
