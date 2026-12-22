using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace SpecMission.Core.State
{
    /// <summary>一个 provider 组合（端点 + 密钥环境变量 + 可用模型）。</summary>
    public class ProviderConfig
    {
        public string Name { get; set; } = "";
        public Llm.LlmBackend Backend { get; set; } = Llm.LlmBackend.Ollama;
        public string OpenAiBaseUrl { get; set; } = "";
        public string OllamaBaseUrl { get; set; } = "";
        public string ApiKeyEnvVar { get; set; } = "";
        public string AnthropicApiKeyEnvVar { get; set; } = "ANTHROPIC_API_KEY";
        public string AnthropicBaseUrl { get; set; } = "";
        public string AnthropicModel { get; set; } = "";
        public int ContextWindow { get; set; } = 32768;
        public List<string> Models { get; set; } = new List<string>();
        public bool SupportsToolCalls { get; set; } = true;
        public bool SupportsImageInput { get; set; } = false;

        public static List<ProviderConfig> Defaults() => new List<ProviderConfig>
        {
            new() { Name = "Ollama", Backend = Llm.LlmBackend.Ollama, OllamaBaseUrl = "http://localhost:9931", ContextWindow = 32768, Models = new List<string> { "qwen2.5:7b" } },
            new() { Name = "llama.cpp", Backend = Llm.LlmBackend.OpenAiCompatible, OpenAiBaseUrl = "http://127.0.0.1:9931/v1", ContextWindow = 32000, Models = new List<string> { "LLM" } },
            new() { Name = "Z-AI", Backend = Llm.LlmBackend.OpenAiCompatible, OpenAiBaseUrl = "https://open.bigmodel.cn/api/paas/v4", ApiKeyEnvVar = "My_Z-AI_API_KEY", ContextWindow = 200000, Models = new List<string> { "glm-4-flash", "glm-4.7-flash" } },
            new() { Name = "Agnes", Backend = Llm.LlmBackend.OpenAiCompatible, OpenAiBaseUrl = "https://api.agnes-ai.cn/v1", ApiKeyEnvVar = "My_Agnes_API_KEY", ContextWindow = 512000, Models = new List<string> { "agnes-2.5-flash" } },
            new() { Name = "Anthropic", Backend = Llm.LlmBackend.Anthropic, AnthropicModel = "claude-sonnet-4-5", ContextWindow = 200000, Models = new List<string> { "claude-sonnet-4-5", "claude-haiku-4-5" } }
        };
    }

    /// <summary>一个可选的 ACP agent server（stdio 启动）。</summary>
    public class AcpServerConfig
    {
        public string Name { get; set; } = "";
        public string Command { get; set; } = "";
        public string Args { get; set; } = "";
        /// <summary>首选模型（provider/model）；留空用 agent 默认值，不在选项中时回退默认。</summary>
        public string Model { get; set; } = "";

        public static List<AcpServerConfig> Defaults() => new()
        {
            new() { Name = "opencode", Command = "opencode", Args = "acp", Model = "opencode/big-pickle" }
        };
    }

    /// <summary>工具栏快捷提示词按钮：点击即把 Prompt/Label 当作用户消息发给 AI。</summary>
    public class QuickAction
    {
        public string Label { get; set; } = "";
        public string Prompt { get; set; } = "";
        public string Kind { get; set; } = "note";

        /// <summary>预置提示词。用户可在 config.json 的 ui.quickActions 里自由改。</summary>
        public static List<QuickAction> Defaults() => new List<QuickAction>
        {
            new() { Label = "Plan", Prompt = "请阅读工作区现有文件，制定计划并写入 plan.md（含任务清单与验收标准）。", Kind = "note" },
            new() { Label = "Execute", Prompt = "请按已确认的计划逐项执行，把成果写入工作区文件。", Kind = "note" },
            new() { Label = "Report", Prompt = "请对照需求逐条验收，把结果写入 report.md（含证据）。", Kind = "note" },
            new() { Label = "Go on", Prompt = "请继续", Kind = "note" },
            new() { Label = "commit git", Prompt = "commit git", Kind = "note" }
        };
    }

    /// <summary>UI 布局偏好，持久化到 config.json。</summary>
    public class UiSettings
    {
        public string Theme { get; set; } = "Dark";
        public string Language { get; set; } = "en"; // en / zh
        public double SidebarWidth { get; set; } = 240;
        public double ConversationWidth { get; set; } = 360;
        public bool SidebarCollapsed { get; set; } = false;
        public bool ConversationCollapsed { get; set; } = false;
        public double TextScale { get; set; } = 1.0;
        /// <summary>推理条目默认是否收起（仍可点箭头展开）；用户输入与 AI 正文始终可见。</summary>
        public bool ReasoningCollapsed { get; set; } = true;
        /// <summary>循环保护：精确重复检测（连续相同工具调用 / 逐字重复文本），检测到后暂停并询问。</summary>
        public bool LoopGuardEnabled { get; set; } = true;
        public int LoopToolRepeat { get; set; } = 10;
        public int LoopTextRepeat { get; set; } = 5;
        public List<string> ExpandedDirs { get; set; } = new List<string>();
        public List<QuickAction> QuickActions { get; set; } = QuickAction.Defaults();
    }

    /// <summary>
    /// shell 配置。auto = 按平台自动选择（Windows 优先 Git Bash），也可指定 bash/cmd/powershell。
    /// ExecutablePath 可给出自定义 shell 可执行文件（如 Git Bash 的 bash.exe）。
    /// </summary>
    public class ShellSettings
    {
        public string Kind { get; set; } = "auto";
        public string ExecutablePath { get; set; } = "";
    }

    /// <summary>最近工作区目录（任务根目录由用户选择，不再放 C 盘）。</summary>
    public class WorkspaceSettings
    {
        public string LastRoot { get; set; } = "";
        public List<string> RecentRoots { get; set; } = new List<string>();
    }

    /// <summary>
    /// 全局配置。版本化 JSON，原子写入；密钥只保存环境变量名。
    /// 配置文件固定为 %APPDATA%\.specmission\config.json。
    /// </summary>
    public class AppSettings
    {
        public int Version { get; set; } = 1;
        public UiSettings Ui { get; set; } = new UiSettings();
        public WorkspaceSettings Workspace { get; set; } = new WorkspaceSettings();
        public ShellSettings Shell { get; set; } = new ShellSettings();
        public Llm.LlmConfig Llm { get; set; } = new Llm.LlmConfig();
        public List<ProviderConfig> Providers { get; set; } = ProviderConfig.Defaults();
        public string ActiveProvider { get; set; } = "Ollama";
        public string ActiveModel { get; set; } = "qwen2.5:7b";
        public string AgentMode { get; set; } = "Spec";
        public string ThinkingLevel { get; set; } = "Medium";

        /// <summary>已选择「总是允许」的资源规则（fetch:origin / file:path / shell:cmd），仅放行同一规则。</summary>
        public List<string> AlwaysApprovedRules { get; set; } = new List<string>();

        /// <summary>当前后端："Builtin" 或某个 acpServers 的 name。</summary>
        public string AgentBackend { get; set; } = "Builtin";

        /// <summary>可选的 ACP agent server 列表（stdio）。后端下拉框第一项为 Builtin，其后是这些 name。</summary>
        public List<AcpServerConfig> AcpServers { get; set; } = AcpServerConfig.Defaults();

        // 旧配置字段（单 server），Normalize 时迁移到 AcpServers，不再直接使用。
        public string AcpCommand { get; set; } = "";
        public string AcpArgs { get; set; } = "";
        public string AcpModel { get; set; } = "";

        private static readonly JsonSerializerOptions Opts = new()
        {
            WriteIndented = true,
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            PropertyNameCaseInsensitive = true,
            ReadCommentHandling = JsonCommentHandling.Skip,
            AllowTrailingCommas = true,
            Converters = { new JsonStringEnumConverter() }
        };

        private static readonly JsonDocumentOptions DocOpts = new()
        {
            CommentHandling = JsonCommentHandling.Skip,
            AllowTrailingCommas = true
        };

        /// <summary>写回配置时附带的选择说明，让用户不用查文档就知道各字段怎么填。</summary>
        private const string ConfigHeader =
            "// SpecMission config (JSONC: // comments and trailing commas are allowed)\n" +
            "// shell.kind: auto | bash | cmd | powershell | pwsh\n" +
            "//   auto = prefer Git Bash on Windows, fall back to cmd.exe if no bash found\n" +
            "// shell.executablePath: optional absolute path to a shell executable, e.g. C:\\Program Files\\Git\\bin\\bash.exe\n" +
            "// ui.language: en | zh;  ui.textScale: font multiplier;  ui.quickActions: toolbar buttons\n" +
            "// ui.reasoningCollapsed: true = reasoning entries start collapsed (arrow toggles); user notes and AI text always visible\n" +
            "// ui.loopGuardEnabled: pause & ask when the model repeats exact tool calls / verbatim text (false = off)\n" +
            "// ui.loopToolRepeat / loopTextRepeat: consecutive identical tool calls / verbatim text repeats before pausing (min 2)\n" +
            "// llm.maxRetries: retry count for rate-limit/5xx/timeout/network failures (0 = off); llm.retryBaseDelayMs: exponential backoff base\n" +
            "// llm.compactionMode: auto | deterministic | model - preferred way to compact context (auto = rules first, model only if still over budget)\n" +
            "// providers[].supportsToolCalls / supportsImageInput: per-model capabilities (function calling / vision); llm.* is the active copy. Image input supports pick & paste; other params use recommended defaults\n" +
            "// agentBackend: \"Builtin\" or a name from acpServers\n" +
            "// acpServers: [{name, command, args, model}] - stdio ACP agents; model empty/unavailable falls back to agent default\n" +
            "// providers: provider/model combinations; apiKeyEnvVar stores an ENV VAR NAME, never the secret\n" +

            "// alwaysApprovedRules: resource-scoped approvals (fetch:https://host, file:/abs/path, shell:cmd); sensitive/environment/system operations are never remembered\n";

        // Windows: %APPDATA%\.specmission；其他平台落到对应的 ApplicationData。
        public ProviderConfig? GetProvider(string name)
            => Providers.FirstOrDefault(p => string.Equals(p.Name, name, System.StringComparison.OrdinalIgnoreCase));

        /// <summary>把当前选择的 provider/model 与思考强度写入 Llm，供 LlmClient 使用。</summary>
        public void ApplyActiveProvider()
        {
            var p = GetProvider(ActiveProvider) ?? Providers.FirstOrDefault() ?? ProviderConfig.Defaults()[0];
            Llm.Backend = p.Backend;
            Llm.OpenAiBaseUrl = p.OpenAiBaseUrl;
            Llm.OllamaBaseUrl = p.OllamaBaseUrl;
            Llm.ApiKeyEnvVar = p.ApiKeyEnvVar;
            Llm.AnthropicApiKeyEnvVar = p.AnthropicApiKeyEnvVar;
            Llm.AnthropicBaseUrl = p.AnthropicBaseUrl;
            Llm.AnthropicModel = string.IsNullOrWhiteSpace(p.AnthropicModel)
                ? (p.Models.FirstOrDefault() ?? Llm.AnthropicModel) : p.AnthropicModel;
            Llm.Model = ActiveModel;
            Llm.ThinkingEffort = ThinkingLevel;
            Llm.ContextWindow = p.ContextWindow > 0 ? p.ContextWindow : 32768;
            Llm.SupportsToolCalls = p.SupportsToolCalls;
            Llm.SupportsImageInput = p.SupportsImageInput;
        }

        private static string Root => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), ".specmission");

        public static string FilePath => Path.Combine(Root, "config.json");

        /// <summary>与 config.json 同目录的用户自定义 agent.md 提示词（存在则追加到系统提示词）。</summary>
        public static string AgentMdPath => Path.Combine(Root, "agent.md");

        /// <summary>排障日志：记录工具执行/审批/快照等过程信息，会话 JSON 只存最终状态。</summary>
        public static string LogPath => Path.Combine(Root, "debug.log");

        public static AppSettings Load()
        {
            try
            {
                if (File.Exists(FilePath))
                {
                    var cfg = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath), Opts) ?? new AppSettings();
                    var migrated = Normalize(cfg);
                    if (migrated) cfg.Save(); // 旧默认值迁移后写回，让用户看到生效
                    return cfg;
                }
            }
            catch
            {
                // 损坏则回默认，不覆盖原文件（避免二次破坏）。
            }
            var fallback = new AppSettings();
            Normalize(fallback);
            return fallback;
        }

        /// <summary>规范化配置；返回是否发生了需要写回的迁移。</summary>
        private static bool Normalize(AppSettings cfg)
        {
            var migrated = false;
            cfg.Version = 1;
            cfg.Ui ??= new UiSettings();
            if (string.IsNullOrWhiteSpace(cfg.Ui.Language)) cfg.Ui.Language = "en";
            cfg.Workspace ??= new WorkspaceSettings();
            cfg.Shell ??= new ShellSettings();
            if (string.IsNullOrWhiteSpace(cfg.Shell.Kind)) cfg.Shell.Kind = "auto";
            cfg.Shell.ExecutablePath ??= "";
            cfg.Llm ??= new Llm.LlmConfig();
            cfg.Providers ??= ProviderConfig.Defaults();
            foreach (var p in cfg.Providers) p.Models ??= new List<string>();
            if (string.IsNullOrWhiteSpace(cfg.ActiveProvider)) cfg.ActiveProvider = "Ollama";
            if (string.IsNullOrWhiteSpace(cfg.ActiveModel)) cfg.ActiveModel = "qwen2.5:7b";
            if (string.IsNullOrWhiteSpace(cfg.AgentMode)) cfg.AgentMode = "Spec";
            if (string.IsNullOrWhiteSpace(cfg.ThinkingLevel)) cfg.ThinkingLevel = "Medium";
            if (string.IsNullOrWhiteSpace(cfg.AgentBackend)) cfg.AgentBackend = "Builtin";
            cfg.AcpServers ??= new List<AcpServerConfig>();
            // 兼容旧配置：acpCommand 曾把「程序名+参数」写在一个字段里（如 "opencode acp"）。
            if (!string.IsNullOrWhiteSpace(cfg.AcpCommand) && cfg.AcpCommand.Contains(' '))
            {
                var parts = cfg.AcpCommand.Split(' ', 2, StringSplitOptions.RemoveEmptyEntries);
                cfg.AcpCommand = parts[0];
                if (string.IsNullOrWhiteSpace(cfg.AcpArgs) && parts.Length > 1) cfg.AcpArgs = parts[1];
            }
            // 旧的单 server 配置迁移到 AcpServers（若列表为空且旧字段有值）。
            if (cfg.AcpServers.Count == 0 && !string.IsNullOrWhiteSpace(cfg.AcpCommand))
                cfg.AcpServers.Add(new AcpServerConfig
                {
                    Name = "opencode", Command = cfg.AcpCommand, Args = cfg.AcpArgs, Model = cfg.AcpModel ?? ""
                });
            if (cfg.AcpServers.Count == 0) cfg.AcpServers = AcpServerConfig.Defaults();
            foreach (var s in cfg.AcpServers)
            {
                if (string.IsNullOrWhiteSpace(s.Name)) s.Name = "acp";
                if (string.IsNullOrWhiteSpace(s.Command)) s.Command = "opencode";
                if (string.IsNullOrWhiteSpace(s.Args)) s.Args = "acp";
                s.Model ??= "";
            }
            // 后端名不在列表中则回退 Builtin。
            if (cfg.AgentBackend != "Builtin" && !cfg.AcpServers.Any(s => s.Name == cfg.AgentBackend))
                cfg.AgentBackend = "Builtin";
            cfg.Ui.ExpandedDirs ??= new List<string>();
            cfg.Ui.QuickActions ??= QuickAction.Defaults();
            cfg.Workspace.RecentRoots ??= new List<string>();
            cfg.AlwaysApprovedRules ??= new List<string>();
            if (cfg.Ui.SidebarWidth <= 0) cfg.Ui.SidebarWidth = 240;
            if (cfg.Ui.ConversationWidth <= 0) cfg.Ui.ConversationWidth = 360;
            if (cfg.Ui.TextScale <= 0) cfg.Ui.TextScale = 1.0;
            // 旧版本默认值 3/3 视为"未配置"，一次性迁移到更保守的安全默认 10/5。
            // 用户主动设成其它值（如 6）则原样保留。
            if (cfg.Ui.LoopToolRepeat == 3) { cfg.Ui.LoopToolRepeat = 10; migrated = true; }
            if (cfg.Ui.LoopTextRepeat == 3) { cfg.Ui.LoopTextRepeat = 5; migrated = true; }
            if (cfg.Ui.LoopToolRepeat < 2) { cfg.Ui.LoopToolRepeat = 10; migrated = true; }
            if (cfg.Ui.LoopTextRepeat < 2) { cfg.Ui.LoopTextRepeat = 5; migrated = true; }
            return migrated;
        }

        /// <summary>配置窗口保存原始 JSON 后触发，主 VM 据此即时重载配置。</summary>
        public static event Action? ConfigChanged;

        /// <summary>供配置窗口使用的原始 JSONC 读取/写入（写入前按 JSONC 校验）。</summary>
        public static string ReadRaw()
        {
            var raw = File.Exists(FilePath)
                ? File.ReadAllText(FilePath)
                : JsonSerializer.Serialize(new AppSettings(), Opts);
            // 老配置文件没有注释头时，在配置窗口里补上说明，用户保存后即写入文件。
            return raw.TrimStart().StartsWith("//", StringComparison.Ordinal)
                ? raw : ConfigHeader + raw;
        }

        public static void WriteRaw(string json)
        {
            using var doc = JsonDocument.Parse(json, DocOpts); // 非法 JSON 直接抛异常，不覆盖原文件
            Directory.CreateDirectory(Root);
            var temp = FilePath + ".tmp";
            try
            {
                File.WriteAllText(temp, json, new System.Text.UTF8Encoding(false));
                // File.Move(overwrite) 会替换文件对象，目标被其他句柄共享读时抛 UnauthorizedAccessException；
                // File.Copy 覆盖内容不替换对象，对被共享读的配置文件更稳妥。
                File.Copy(temp, FilePath, overwrite: true);
            }
            finally
            {
                if (File.Exists(temp)) File.Delete(temp);
            }
            ConfigChanged?.Invoke();
        }

        /// <summary>原子写：先写临时文件再重命名，避免中断产生半截配置。</summary>
        public void Save()
        {
            Directory.CreateDirectory(Root);
            Version = 1;
            var json = ConfigHeader + JsonSerializer.Serialize(this, Opts);
            var temp = FilePath + ".tmp";
            try
            {
                File.WriteAllText(temp, json, new System.Text.UTF8Encoding(false));
                File.Copy(temp, FilePath, overwrite: true);
            }
            finally
            {
                if (File.Exists(temp)) File.Delete(temp);
            }
        }
    }
}
