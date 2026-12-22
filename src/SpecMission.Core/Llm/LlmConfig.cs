using System;
using System.Collections.Generic;

namespace SpecMission.Core.Llm
{
    /// <summary>上下文压缩的优选方式。</summary>
    public enum CompactionMode
    {
        Auto,          // 无模型规则先行，仍超限才用模型摘要（默认）
        Deterministic, // 只用规则，不调用模型（省钱/离线/额度耗尽）
        Model          // 优先用模型分块摘要（质量高），模型失败时回退到规则
    }

    public enum LlmBackend
    {
        OpenAiCompatible,
        Ollama,
        LlamaCpp,
        Anthropic
    }

    /// <summary>
    /// LLM 配置。支持 OpenAI 兼容 endpoint、本地 Ollama / llama.cpp server 与 Anthropic。
    /// 密钥不落盘：仅保存环境变量名，运行时从环境读取；绝不写入 settings.json 或日志。
    /// 默认 Ollama，端口 9931。
    /// </summary>
    public class LlmConfig
    {
        public LlmBackend Backend { get; set; } = LlmBackend.Ollama;

        /// <summary>
        /// 完整的 OpenAI 兼容 base url（由使用者显式提供，不做路径猜测）。不同提供商路径不同：
        /// http://localhost:9931/v1、https://openrouter.ai/api/v1、https://api.groq.com/openai/v1 等。
        /// SDK 会在其后拼接 chat/completions，因此结尾可带可不带 '/'。
        /// </summary>
        public string OpenAiBaseUrl { get; set; } = "http://localhost:9931/v1";

        /// <summary>Ollama / llama.cpp 服务地址。根地址（无 path）自动补 /v1；已带路径则原样使用。</summary>
        public string OllamaBaseUrl { get; set; } = "http://localhost:9931";

        /// <summary>OpenAI 兼容服务的 API key 环境变量名（只存名字，不存密钥本身）。本地服务可留空。</summary>
        public string ApiKeyEnvVar { get; set; } = "";

        /// <summary>Anthropic API key 环境变量名（默认 ANTHROPIC_API_KEY）。</summary>
        public string AnthropicApiKeyEnvVar { get; set; } = "ANTHROPIC_API_KEY";

        /// <summary>Anthropic 可选自定义端点（Foundry/代理）；留空用官方地址。</summary>
        public string AnthropicBaseUrl { get; set; } = "";

        /// <summary>Anthropic 模型名，例：claude-sonnet-4-5。</summary>
        public string AnthropicModel { get; set; } = "claude-sonnet-4-5";

        /// <summary>模型名，例：gpt-4o / qwen2.5:7b / agnes-2.5-flash</summary>
        public string Model { get; set; } = "qwen2.5:7b";

        public int MaxTokens { get; set; } = 8192;

        /// <summary>模型上下文窗口（token），用于 UI 显示「当前/最大」。</summary>
        public int ContextWindow { get; set; } = 32768;
        public double Temperature { get; set; } = 0.2;

        /// <summary>是否清除正文中内联的思考块（&lt;think&gt;...&lt;/think&gt;）。</summary>
        public bool StripInlineThinking { get; set; } = true;

        /// <summary>思考强度：None / Low / Medium / High / ExtraHigh。</summary>
        public string ThinkingEffort { get; set; } = "Medium";

        /// <summary>LLM 调用失败（限流/5xx/超时/网络）时的最大重试次数，0=不重试。</summary>
        public int MaxRetries { get; set; } = 4;

        /// <summary>重试指数退避的基准毫秒，实际延迟带±30%抖动。</summary>
        public int RetryBaseDelayMs { get; set; } = 1000;

        /// <summary>上下文压缩的优选方式：auto（规则先行）/ deterministic（只规则）/ model（模型摘要优先）。</summary>
        public CompactionMode CompactionMode { get; set; } = CompactionMode.Auto;

        /// <summary>模型是否支持工具调用（function calling）。关闭后即使 Spec/Plan 模式也不注册工具。</summary>
        public bool SupportsToolCalls { get; set; } = true;

        /// <summary>模型是否支持图像输入（vision）。开启后输入框可选图/粘贴图片。</summary>
        public bool SupportsImageInput { get; set; } = false;

        // 以下为内置推荐值，不暴露为用户配置项
        public static readonly string[] ImageMediaTypes =
            { "image/png", "image/jpeg", "image/gif", "image/webp" };
        public const int MaxImageBytes = 20 * 1024 * 1024;
        public const int MaxToolRounds = 40;

        public LlmConfig Clone()
        {
            return new LlmConfig
            {
                Backend = Backend,
                OpenAiBaseUrl = OpenAiBaseUrl,
                OllamaBaseUrl = OllamaBaseUrl,
                ApiKeyEnvVar = ApiKeyEnvVar,
                AnthropicApiKeyEnvVar = AnthropicApiKeyEnvVar,
                AnthropicBaseUrl = AnthropicBaseUrl,
                AnthropicModel = AnthropicModel,
                Model = Model,
                MaxTokens = MaxTokens,
                Temperature = Temperature,
                StripInlineThinking = StripInlineThinking,
                ThinkingEffort = ThinkingEffort,
                ContextWindow = ContextWindow,
                MaxRetries = MaxRetries,
                RetryBaseDelayMs = RetryBaseDelayMs,
                CompactionMode = CompactionMode,
                SupportsToolCalls = SupportsToolCalls,
                SupportsImageInput = SupportsImageInput
            };
        }

    }
}
