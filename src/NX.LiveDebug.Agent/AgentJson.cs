using System.IO;
using System.Runtime.Serialization.Json;
using System.Text;

namespace NX.LiveDebug.Agent
{
    /// <summary>
    /// JSON 编解码。DataContractJsonSerializer 原生支持 [DataContract]/[DataMember]，
    /// 与 Contracts 的 camelCase 命名一致，且与 Host 侧 System.Text.Json 互通。
    /// </summary>
    public static class AgentJson
    {
        public static string Serialize<T>(T value)
        {
            using (MemoryStream stream = new MemoryStream())
            {
                DataContractJsonSerializer serializer =
                    new DataContractJsonSerializer(typeof(T));

                serializer.WriteObject(stream, value);

                return Encoding.UTF8.GetString(stream.ToArray());
            }
        }

        public static T Deserialize<T>(string json)
        {
            using (MemoryStream stream =
                new MemoryStream(Encoding.UTF8.GetBytes(json)))
            {
                DataContractJsonSerializer serializer =
                    new DataContractJsonSerializer(typeof(T));

                return (T)serializer.ReadObject(stream);
            }
        }
    }
}
