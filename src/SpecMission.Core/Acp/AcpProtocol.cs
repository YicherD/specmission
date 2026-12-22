using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace SpecMission.Core.Acp
{
    /// <summary>ACP v1 的 JSON-RPC 2.0 信封（x: ACP 使用换行分隔 JSON）。</summary>
    public class RpcMessage
    {
        [JsonPropertyName("jsonrpc")] public string JsonRpc { get; set; } = "2.0";
        [JsonPropertyName("id")] public JsonElement Id { get; set; }
        [JsonPropertyName("method")] public string? Method { get; set; }
        [JsonPropertyName("params")] public JsonElement Params { get; set; }
        [JsonPropertyName("result")] public JsonElement Result { get; set; }
        [JsonPropertyName("error")] public RpcError? Error { get; set; }

        public bool HasId => Id.ValueKind != JsonValueKind.Undefined && Id.ValueKind != JsonValueKind.Null;
    }

    public class RpcError
    {
        [JsonPropertyName("code")] public int Code { get; set; }
        [JsonPropertyName("message")] public string Message { get; set; } = "";
    }

    public class InitializeResult
    {
        [JsonPropertyName("protocolVersion")] public int ProtocolVersion { get; set; }
        [JsonPropertyName("agentInfo")] public AgentInfo AgentInfo { get; set; } = new();
        [JsonPropertyName("agentCapabilities")] public AgentCapabilities Capabilities { get; set; } = new();
    }

    public class AgentInfo
    {
        [JsonPropertyName("name")] public string Name { get; set; } = "";
        [JsonPropertyName("version")] public string Version { get; set; } = "";
    }

    public class AgentCapabilities
    {
        [JsonPropertyName("loadSession")] public bool LoadSession { get; set; }
        [JsonPropertyName("promptCapabilities")] public PromptCapabilities PromptCapabilities { get; set; } = new();
    }

    /// <summary>agent 在 initialize 时声明的 prompt 内容块能力；image 为 true 时 session/prompt 可带图片。</summary>
    public class PromptCapabilities
    {
        [JsonPropertyName("image")] public bool Image { get; set; }
        [JsonPropertyName("audio")] public bool Audio { get; set; }
        [JsonPropertyName("embeddedContext")] public bool EmbeddedContext { get; set; }
    }

    public class NewSessionResult
    {
        [JsonPropertyName("sessionId")] public string SessionId { get; set; } = "";
        [JsonPropertyName("configOptions")] public List<ConfigOption> ConfigOptions { get; set; } = new();
    }

    /// <summary>session/new 返回的 config option（select/bool 兼容）。</summary>
    public class ConfigOption
    {
        [JsonPropertyName("id")] public string Id { get; set; } = "";
        [JsonPropertyName("name")] public string Name { get; set; } = "";
        [JsonPropertyName("category")] public string Category { get; set; } = "";
        [JsonPropertyName("type")] public string Type { get; set; } = "";
        public string CurrentValue { get; set; } = "";
        public List<ConfigOptionValue> Options { get; set; } = new();

        public static ConfigOption Parse(JsonElement raw)
        {
            var o = new ConfigOption
            {
                Id = GetStr(raw, "id"), Name = GetStr(raw, "name"),
                Category = GetStr(raw, "category"), Type = GetStr(raw, "type")
            };
            if (raw.ValueKind != JsonValueKind.Object) return o;
            if (raw.TryGetProperty("currentValue", out var cv))
            {
                o.CurrentValue = cv.ValueKind switch
                {
                    JsonValueKind.String => cv.GetString() ?? "",
                    JsonValueKind.True => "true",
                    JsonValueKind.False => "false",
                    JsonValueKind.Number => cv.GetRawText(),
                    _ => ""
                };
            }
            if (raw.TryGetProperty("options", out var opts) && opts.ValueKind == JsonValueKind.Array)
                foreach (var v in opts.EnumerateArray())
                    o.Options.Add(new ConfigOptionValue { Value = GetStr(v, "value"), Name = GetStr(v, "name") });
            return o;
        }

        private static string GetStr(JsonElement e, string name)
            => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String
                ? v.GetString() ?? "" : "";
    }

    public class ConfigOptionValue
    {
        public string Value { get; set; } = "";
        public string Name { get; set; } = "";
    }

    public class PromptResult
    {
        [JsonPropertyName("stopReason")] public string StopReason { get; set; } = "";
        [JsonPropertyName("usage")] public JsonElement Usage { get; set; }
    }

    /// <summary>agent 反向发来的权限请求。</summary>
    public class PermissionRequest
    {
        [JsonPropertyName("sessionId")] public string SessionId { get; set; } = "";
        [JsonPropertyName("toolCall")] public ToolCallInfo ToolCall { get; set; } = new();
        [JsonPropertyName("options")] public List<PermissionOption> Options { get; set; } = new();
    }

    public class ToolCallInfo
    {
        [JsonPropertyName("toolCallId")] public string ToolCallId { get; set; } = "";
        [JsonPropertyName("title")] public string Title { get; set; } = "";
        [JsonPropertyName("kind")] public string Kind { get; set; } = "";
        [JsonPropertyName("rawInput")] public JsonElement RawInput { get; set; }
    }

    public class PermissionOption
    {
        [JsonPropertyName("optionId")] public string OptionId { get; set; } = "";
        [JsonPropertyName("name")] public string Name { get; set; } = "";
        [JsonPropertyName("kind")] public string Kind { get; set; } = "";
    }

    /// <summary>session/update 通知：agent 侧持续推送的流式事件。</summary>
    public class SessionUpdate
    {
        public string SessionId { get; set; } = "";
        public JsonElement Update { get; set; }

        /// <summary>message chunk 的消息 ID；UI 用它作 StreamId 把流式片段合并成一条。</summary>
        public string MessageId
        {
            get
            {
                if (Update.ValueKind == JsonValueKind.Object && Update.TryGetProperty("messageId", out var v))
                    return v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
                return "";
            }
        }

        public string Type
        {
            get
            {
                if (Update.ValueKind == JsonValueKind.Object && Update.TryGetProperty("sessionUpdate", out var v))
                    return v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
                return "";
            }
        }

        /// <summary>usage_update.used：agent 上报的已用 token（来自实际模型响应）。</summary>
        public long UsedTokens => GetNumber("used");

        /// <summary>usage_update.size：agent 上报的上下文窗口大小。</summary>
        public long WindowTokens => GetNumber("size");

        private long GetNumber(string name)
            => Update.ValueKind == JsonValueKind.Object && Update.TryGetProperty(name, out var v) &&
               v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out var n) ? n : 0;

        public string Text
        {
            get
            {
                if (Update.ValueKind != JsonValueKind.Object) return "";
                // agent_message_chunk / agent_thought_chunk: content.text
                if (Update.TryGetProperty("content", out var content) && content.ValueKind == JsonValueKind.Object &&
                    content.TryGetProperty("text", out var text) && text.ValueKind == JsonValueKind.String)
                    return text.GetString() ?? "";
                return "";
            }
        }
    }
}
