using System;
using System.Collections.Generic;
using System.Runtime.Serialization;

namespace NX.LiveDebug.Contracts
{
    /// <summary>
    /// 轨迹事件中的一个键值对。使用对象数组而非 Dictionary，
    /// 以保证 DataContractJsonSerializer（Agent 侧）与 System.Text.Json（Host 侧）互通：
    /// 两者对 Dictionary 的编码约定不同（Key/Value 数组 vs JSON 对象），
    /// 而具名属性的对象数组在两侧都能正确序列化/反序列化。
    /// </summary>
    [DataContract]
    public class TraceField
    {
        [DataMember(Name = "name")]
        public string Name { get; set; }

        [DataMember(Name = "value")]
        public string Value { get; set; }

        /// <summary>
        /// 兼容 Agent 侧旧版 DataContractJsonSerializer 对 Dictionary 的
        /// [{"Key":..,"Value":..}] 编码。只写属性不会被序列化输出，
        /// 仅用于在 Host 反序列化旧格式时回填 Name。
        /// </summary>
        public string Key { set { Name = value; } }
    }

    /// <summary>
    /// 单次埋点事件。插件在执行过程中通过 AgentTrace.Emit 写入，
    /// 用于替代断点调试时"查看中间变量/执行位置"的需求。
    /// </summary>
    [DataContract]
    public class TraceEvent
    {
        [DataMember(Name = "seq")]
        public int Seq { get; set; }

        [DataMember(Name = "stage")]
        public string Stage { get; set; }

        [DataMember(Name = "message")]
        public string Message { get; set; }

        [DataMember(Name = "fields")]
        public TraceField[] Fields { get; set; }

        [DataMember(Name = "timestamp")]
        public string Timestamp { get; set; }
    }

    /// <summary>
    /// 进程内执行轨迹采集器。运行于 NX 进程内，与 Agent 共享 Contracts 程序集实例。
    ///
    /// 用法（插件侧）：
    ///   AgentTrace.Emit("phase", "after block created", "featureCount", "9");
    ///   AgentTrace.EmitValue("value", "area", 1234.5);
    ///
    /// 采集由 PluginExecutor 在一次插件调用前 BeginCapture、调用后 EndCapture；
    /// 即使插件抛异常也会在 finally 中取回已记录的轨迹。
    /// 不引用 NXOpen、不依赖 VS，线程安全，且永不向调用方抛异常。
    /// </summary>
    public static class AgentTrace
    {
        private static readonly object Sync = new object();
        private static List<TraceEvent> _events;
        private static int _sequence;

        /// <summary>当前是否处于采集窗口内。插件可用它避免无谓的埋点开销。</summary>
        public static bool IsCapturing
        {
            get { lock (Sync) { return _events != null; } }
        }

        /// <summary>开启一次采集。重复调用会重置上一次的轨迹。</summary>
        public static void BeginCapture()
        {
            lock (Sync)
            {
                _events = new List<TraceEvent>();
                _sequence = 0;
            }
        }

        /// <summary>结束采集并返回事件数组；无采集窗口时返回空数组。</summary>
        public static TraceEvent[] EndCapture()
        {
            lock (Sync)
            {
                TraceEvent[] result = _events == null
                    ? new TraceEvent[0]
                    : _events.ToArray();
                _events = null;
                return result;
            }
        }

        /// <summary>写入一条轨迹事件。可附任意键值对，用于承载局部变量快照。</summary>
        public static void Emit(string stage, string message, params string[] keyValuePairs)
        {
            try
            {
                lock (Sync)
                {
                    if (_events == null)
                        return;

                    var fields = new System.Collections.Generic.List<TraceField>();
                    for (int i = 0; i + 1 < keyValuePairs.Length; i += 2)
                    {
                        string key = keyValuePairs[i];
                        if (!string.IsNullOrEmpty(key))
                        {
                            fields.Add(new TraceField
                            {
                                Name = key,
                                Value = keyValuePairs[i + 1] ?? string.Empty
                            });
                        }
                    }

                    var ev = new TraceEvent
                    {
                        Seq = ++_sequence,
                        Stage = stage ?? string.Empty,
                        Message = message ?? string.Empty,
                        Timestamp = DateTime.Now.ToString("HH:mm:ss.fff"),
                        Fields = fields.ToArray()
                    };

                    _events.Add(ev);
                }
            }
            catch
            {
                // 埋点失败绝不能影响插件执行。
            }
        }

        /// <summary>写入一个数值型变量快照。</summary>
        public static void EmitValue<T>(string stage, string name, T value)
        {
            Emit(stage, name, "value", value == null ? "<null>" : Convert.ToString(value));
        }
    }
}
