using System;
using System.Collections.Generic;
using NX.LiveDebug.Contracts;

namespace NX.LiveDebug.Host
{
    /// <summary>
    /// 断言引擎。纯数据比较，不触及 NX API，可在任意线程运行、可离线单测。
    /// 输入为执行前后的 ModelSnapshot 与规则列表，输出 AssertionReport。
    /// </summary>
    public static class AssertionEngine
    {
        /// <summary>
        /// 对一组规则求值。规则为 null 或空时返回 Passed=true、Total=0。
        /// </summary>
        public static AssertionReport Evaluate(
            ModelSnapshot before,
            ModelSnapshot after,
            IList<AssertionRule> rules)
        {
            AssertionReport report = new AssertionReport
            {
                Results = new List<AssertionResult>(),
                Passed = true
            };

            if (rules == null || rules.Count == 0)
                return report;

            foreach (AssertionRule rule in rules)
            {
                AssertionResult result = EvaluateOne(before, after, rule);
                report.Results.Add(result);
                if (result.Passed)
                    report.PassedCount++;
                else
                    report.FailedCount++;
            }

            report.Total = report.Results.Count;
            report.Passed = report.FailedCount == 0;
            return report;
        }

        private static AssertionResult EvaluateOne(
            ModelSnapshot before,
            ModelSnapshot after,
            AssertionRule rule)
        {
            AssertionResult result = new AssertionResult
            {
                Field = rule.Field,
                Op = rule.Op,
                Description = rule.Description
            };

            string field = (rule.Field ?? string.Empty).Trim().ToLowerInvariant();
            string op = (rule.Op ?? "eq").Trim().ToLowerInvariant();
            result.Op = op;

            try
            {
                if (field == "partname" || field == "partfullpath")
                {
                    string b = field == "partname"
                        ? (before == null ? null : before.PartName)
                        : (before == null ? null : before.PartFullPath);
                    string a = field == "partname"
                        ? (after == null ? null : after.PartName)
                        : (after == null ? null : after.PartFullPath);
                    result.ActualBefore = b;
                    result.ActualAfter = a;
                    EvaluateString(result, op, b, a, rule.ExpectedString);
                }
                else
                {
                    int b = ReadInt(before, field);
                    int a = ReadInt(after, field);
                    result.ActualBefore = b.ToString();
                    result.ActualAfter = a.ToString();
                    EvaluateInt(result, op, b, a, rule.Expected);
                }
            }
            catch (Exception ex)
            {
                result.Passed = false;
                result.Message = "断言求值异常: " + ex.Message;
            }

            return result;
        }

        private static void EvaluateString(
            AssertionResult result,
            string op,
            string before,
            string after,
            string expected)
        {
            bool passed;
            switch (op)
            {
                case "eq":
                    passed = string.Equals(after, expected, StringComparison.Ordinal);
                    break;
                case "ne":
                    passed = !string.Equals(after, expected, StringComparison.Ordinal);
                    break;
                case "same":
                    passed = string.Equals(before, after, StringComparison.Ordinal);
                    break;
                default:
                    result.Passed = false;
                    result.Message = "字符串字段不支持操作: " + op;
                    return;
            }

            result.Passed = passed;
            result.Message = passed
                ? string.Empty
                : "期望 " + (expected ?? "<null>") + "，实际 " + (after ?? "<null>");
        }

        private static void EvaluateInt(
            AssertionResult result,
            string op,
            int before,
            int after,
            int expected)
        {
            int value = op == "delta" ? after - before : after;
            bool passed;
            switch (op)
            {
                case "eq":    passed = value == expected; break;
                case "ne":    passed = value != expected; break;
                case "gt":    passed = value > expected;  break;
                case "gte":   passed = value >= expected; break;
                case "lt":    passed = value < expected;  break;
                case "lte":   passed = value <= expected; break;
                case "delta": passed = value == expected; break;
                default:
                    result.Passed = false;
                    result.Message = "不支持操作: " + op;
                    return;
            }

            result.Passed = passed;
            string target = op == "delta"
                ? "增量期望 " + expected + "，实际增量 " + value
                : "期望 " + expected + "，实际 " + value;
            result.Message = passed ? string.Empty : target;
        }

        private static int ReadInt(ModelSnapshot snapshot, string field)
        {
            if (snapshot == null)
                return 0;

            switch (field)
            {
                case "bodycount":      return snapshot.BodyCount;
                case "solidbodycount": return snapshot.SolidBodyCount;
                case "sheetbodycount": return snapshot.SheetBodyCount;
                case "featurecount":   return snapshot.FeatureCount;
                case "objectcount":    return snapshot.ObjectCount;
                default:
                    throw new ArgumentException("未知数值字段: " + field);
            }
        }
    }
}
