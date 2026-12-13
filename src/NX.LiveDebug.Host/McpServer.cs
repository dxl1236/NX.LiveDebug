using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Nodes;
using NX.LiveDebug.Contracts;

namespace NX.LiveDebug.Host
{
    /// <summary>
    /// 最小 MCP STDIO Server（基于 MCP 2025-03-26 规范，JSON-RPC 2.0 + 换行分帧）。
    /// 零外部依赖，工具直接调用 Host 的公共管理器类。
    /// 仅使用 stdin/stdout 通信；所有日志必须写 stderr，避免污染协议帧。
    /// </summary>
    public static class McpServer
    {
        private const string ProtocolVersion = "2025-03-26";
        private const string ServerName = "nx-live-debug";
        private const string ServerVersion = "1.0.0";

        private static readonly JsonSerializerOptions JsonOptions =
            new JsonSerializerOptions
            {
                PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
                WriteIndented = false
            };

        /// <summary>
        /// 进入 MCP stdio 循环，直到 stdin 关闭。返回进程退出码。
        /// </summary>
        public static int Run()
        {
            string line;
            while ((line = Console.In.ReadLine()) != null)
            {
                if (string.IsNullOrWhiteSpace(line))
                    continue;

                JsonObject response;
                try
                {
                    response = HandleLine(line);
                }
                catch (Exception ex)
                {
                    // 服务器内部异常按 JSON-RPC internal error 返回，不终止 stdio 循环。
                    response = Error(null, -32603, "Internal error: " + ex.Message);
                    Console.Error.WriteLine("[MCP] internal error: " + ex);
                }
                if (response != null)
                {
                    Console.Out.WriteLine(response.ToJsonString(JsonOptions));
                    Console.Out.Flush();
                }
            }
            return 0;
        }

        private static JsonObject HandleLine(string line)
        {
            JsonObject request;
            try
            {
                request = JsonNode.Parse(line) as JsonObject;
                if (request == null)
                    return Error(null, -32700, "Parse error: not a JSON object");
            }
            catch
            {
                return Error(null, -32700, "Parse error: invalid JSON");
            }

            JsonNode idNode;
            request.TryGetPropertyValue("id", out idNode);
            JsonNode id = idNode?.DeepClone();

            JsonNode methodNode;
            if (!request.TryGetPropertyValue("method", out methodNode)
                || methodNode == null)
            {
                return Error(id, -32600, "Invalid request: missing method");
            }

            string method = methodNode.GetValue<string>();
            JsonObject parameters = null;
            JsonNode paramsNode;
            if (request.TryGetPropertyValue("params", out paramsNode))
                parameters = paramsNode as JsonObject;

            // 通知（无 id）：不返回响应。
            if (id == null)
            {
                // notifications/initialized 等：忽略即可。
                return null;
            }

            switch (method)
            {
                case "initialize":
                    return Initialize(id, parameters);
                case "ping":
                    return Result(id, new JsonObject());
                case "tools/list":
                    return ToolsList(id);
                case "tools/call":
                    return ToolsCall(id, parameters);
                default:
                    return Error(id, -32601, "Method not found: " + method);
            }
        }

        private static JsonObject Initialize(JsonNode id, JsonObject parameters)
        {
            string version = ProtocolVersion;
            if (parameters != null)
            {
                JsonNode pv;
                if (parameters.TryGetPropertyValue("protocolVersion", out pv)
                    && pv != null)
                {
                    // 支持请求版本则回显，否则用本服务器版本（规范：回显或返回支持版本）。
                    version = pv.GetValue<string>() ?? ProtocolVersion;
                }
            }

            var result = new JsonObject
            {
                ["protocolVersion"] = version,
                ["capabilities"] = new JsonObject
                {
                    ["tools"] = new JsonObject { ["listChanged"] = false }
                },
                ["serverInfo"] = new JsonObject
                {
                    ["name"] = ServerName,
                    ["version"] = ServerVersion
                },
                ["instructions"] =
                    "NX LiveDebug MCP Server. 通过 Named Pipe 控制真实 NX 12.0.2 进程内的 Agent。"
            };
            return Result(id, result);
        }

        private static JsonObject ToolsList(JsonNode id)
        {
            var tools = new JsonArray();
            foreach (ToolDefinition tool in ToolCatalog.All)
            {
                tools.Add(new JsonObject
                {
                    ["name"] = tool.Name,
                    ["description"] = tool.Description,
                    ["inputSchema"] = JsonNode.Parse(tool.InputSchema)
                });
            }
            return Result(id, new JsonObject { ["tools"] = tools });
        }

        private static JsonObject ToolsCall(JsonNode id, JsonObject parameters)
        {
            if (parameters == null)
                return Error(id, -32602, "Invalid params: missing params object");

            JsonNode nameNode;
            string name = parameters.TryGetPropertyValue("name", out nameNode)
                && nameNode != null ? nameNode.GetValue<string>() : null;
            if (string.IsNullOrEmpty(name))
                return Error(id, -32602, "Invalid params: missing tool name");

            JsonObject arguments = null;
            JsonNode argsNode;
            if (parameters.TryGetPropertyValue("arguments", out argsNode))
                arguments = argsNode as JsonObject ?? new JsonObject();

            ToolDefinition definition = ToolCatalog.Find(name);
            if (definition == null)
                return Error(id, -32602, "Unknown tool: " + name);

            try
            {
                ToolOutcome outcome = definition.Execute(new JsonObjectLike(arguments));
                var content = new JsonArray();
                content.Add(new JsonObject
                {
                    ["type"] = "text",
                    ["text"] = outcome.Text
                });
                var result = new JsonObject
                {
                    ["content"] = content,
                    ["isError"] = outcome.IsError
                };
                return Result(id, result);
            }
            catch (Exception ex)
            {
                // 工具执行异常按 tool execution error 报告（isError=true），非协议错误。
                var content = new JsonArray();
                content.Add(new JsonObject
                {
                    ["type"] = "text",
                    ["text"] = "工具执行异常: " + ex
                });
                return Result(id, new JsonObject
                {
                    ["content"] = content,
                    ["isError"] = true
                });
            }
        }

        private static JsonObject Result(JsonNode id, JsonObject result)
        {
            return new JsonObject
            {
                ["jsonrpc"] = "2.0",
                ["id"] = id?.DeepClone(),
                ["result"] = result
            };
        }

        private static JsonObject Error(JsonNode id, int code, string message)
        {
            return new JsonObject
            {
                ["jsonrpc"] = "2.0",
                ["id"] = id?.DeepClone(),
                ["error"] = new JsonObject
                {
                    ["code"] = code,
                    ["message"] = message
                }
            };
        }
    }

    public class ToolOutcome
    {
        public string Text { get; set; }
        public bool IsError { get; set; }
    }
}
