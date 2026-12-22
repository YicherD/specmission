using System;
using System.ClientModel;
using System.Collections.Generic;
using Anthropic;
using Anthropic.Core;
using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;
using OpenAI;

namespace SpecMission.Core.Llm
{
    /// <summary>
    /// LLM 客户端封装。基于 Microsoft Agent Framework 的 IChatClient：
    /// - OpenAiCompatible: 任意 OpenAI 协议服务
    /// - Ollama: 通过 Ollama 的 /v1 兼容端点
    /// - LlamaCpp: 通过 llama.cpp server 的 /v1 兼容端点
    /// </summary>
    public class LlmClient
    {
        private readonly LlmConfig _cfg;

        public LlmClient(LlmConfig cfg)
        {
            _cfg = cfg ?? throw new ArgumentNullException(nameof(cfg));
        }

        public LlmConfig Config => _cfg;

        /// <summary>
        /// 解析 OpenAI 兼容 base url：
        /// - OpenAiCompatible / LlamaCpp：完全采用 OpenAiBaseUrl，不猜测或追加 /v1（支持 /api/v1 等自定义路径）。
        /// - Ollama：兼容旧配置，根地址（无 path）自动补 /v1；已带路径则原样使用。
        /// 返回值以单个 '/' 结尾，SDK 会在其后拼接 chat/completions。
        /// </summary>
        public string ResolveBaseUrl()
        {
            string raw;
            if (_cfg.Backend == LlmBackend.Ollama)
            {
                var ollama = _cfg.OllamaBaseUrl.TrimEnd('/');
                var uri = new Uri(ollama);
                raw = string.IsNullOrEmpty(uri.AbsolutePath.Trim('/')) ? ollama + "/v1" : ollama;
            }
            else
            {
                raw = _cfg.OpenAiBaseUrl;
            }
            return raw.TrimEnd('/') + "/";
        }

        /// <summary>从环境变量读取密钥；只按变量名读取，绝不落盘或进入日志。</summary>
        private static string? ResolveKey(string envVar)
        {
            return string.IsNullOrWhiteSpace(envVar) ? null : Environment.GetEnvironmentVariable(envVar);
        }

        /// <summary>创建底层 IChatClient（OpenAI 兼容路径）。</summary>
        public IChatClient CreateChatClient()
        {
            var options = new OpenAIClientOptions { Endpoint = new Uri(ResolveBaseUrl()) };
            var apiKey = ResolveKey(_cfg.ApiKeyEnvVar) ?? "no-key";
            var openAi = new OpenAIClient(new ApiKeyCredential(apiKey), options);
            return openAi.GetChatClient(_cfg.Model).AsIChatClient();
        }

        /// <summary>
        /// 创建带指令与工具的 AIAgent（按 backend 分派客户端）。
        /// contextProviders 用于注册 MAF 内置能力（文件访问 / 待办等）。
        /// </summary>
        public AIAgent CreateAgent(string instructions, IList<AITool>? tools = null, string name = "SpecAgent",
            AIContextProvider[]? contextProviders = null)
        {
            IChatClient client;
            if (_cfg.Backend == LlmBackend.Anthropic)
            {
                var options = new ClientOptions { ApiKey = ResolveKey(_cfg.AnthropicApiKeyEnvVar) ?? "" };
                if (!string.IsNullOrWhiteSpace(_cfg.AnthropicBaseUrl))
                    options.BaseUrl = _cfg.AnthropicBaseUrl;
                client = new AnthropicClient(options).AsIChatClient();
            }
            else
            {
                client = CreateChatClient();
            }

            // 重试只包裹底层传输：工具执行结果不经过它。
            if (_cfg.MaxRetries > 0)
                client = new RetryChatClient(client, _cfg);

            // context providers 直接配置在 agent options 上：其工具（file_access_* / todos_*）
            // 会在每次请求时注入 ChatOptions.Tools，与自定义工具共存。
            var agentOptions = new ChatClientAgentOptions
            {
                Name = name,
                ChatOptions = new ChatOptions { Tools = tools, Instructions = instructions },
                AIContextProviders = contextProviders
            };
            return client.AsAIAgent(agentOptions);
        }

        /// <summary>采样参数（temperature / max tokens）。</summary>
        public ChatOptions CreateChatOptions()
        {
            var effort = _cfg.ThinkingEffort switch
            {
                "None" => ReasoningEffort.None,
                "Low" => ReasoningEffort.Low,
                "High" => ReasoningEffort.High,
                "ExtraHigh" => ReasoningEffort.ExtraHigh,
                _ => ReasoningEffort.Medium
            };
            return new ChatOptions
            {
                Temperature = (float)_cfg.Temperature,
                MaxOutputTokens = _cfg.MaxTokens,
                Reasoning = new ReasoningOptions { Effort = effort }
            };
        }
    }
}
