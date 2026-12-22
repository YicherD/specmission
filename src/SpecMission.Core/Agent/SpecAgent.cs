// MAF 1.29 把文件访问 / Todo provider 标记为实验性（MAAI001）；本项目显式选用并接受后续版本可能变更。
#pragma warning disable MAAI001

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Agents.AI;
using Microsoft.Agents.AI.Compaction;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging.Abstractions;
using SpecMission.Core.Llm;
using SpecMission.Core.State;

namespace SpecMission.Core.Agent
{
    /// <summary>
    /// 流式事件类型。UI 层订阅这些事件渲染日志。
    /// </summary>
    public enum AgentEventType
    {
        Thought,      // agent 正文文本
        Reasoning,    // 模型推理 / 思考（可单独隐藏）
        ToolCall,     // 调用工具前
        ToolResult,   // 工具结果
        Error,
        Done
    }

    public class AgentEvent
    {
        public AgentEventType Type { get; set; } = AgentEventType.Thought;
        public string Text { get; set; } = "";
        public string Tool { get; set; } = "";
        public string Args { get; set; } = "";

        /// <summary>同一次运行的流式片段 ID，UI 侧合并到同一条日志。</summary>
        public string StreamId { get; set; } = "";
    }

    /// <summary>上下文压缩结果：UI 状态栏与排障日志都用它。</summary>
    public sealed class CompactionResult
    {
        public bool Compacted { get; set; }
        public string Method { get; set; } = "";
        public string Message { get; set; } = "";
        public int BeforeMessages { get; set; }
        public int AfterMessages { get; set; }
        public int BeforeChars { get; set; }
        public int AfterChars { get; set; }
    }

    /// <summary>
    /// SpecAgent：基于 Microsoft Agent Framework 的通用文件任务 agent。
    /// 文件与任务进度全部由 AI 通过工具自行管理；程序侧只负责会话持久化、审批、
    /// 上下文压缩与中断标记。危险命令走 MAF tool approval。
    /// </summary>
    public class SpecAgent
    {
        /// <summary>单轮内审批/工具重试的硬上限，避免异常模型反复调需审批工具导致无限空转。</summary>
        private const int MaxApprovalRounds = 20;

        private readonly LlmClient _llm;
        private readonly MissionTools _tools;
        private readonly Func<AgentEvent, Task> _onEvent;
        private readonly Func<ApprovalRequest, Task<bool>>? _onApproval;
        private readonly AgentState _state; // 仅用于异常退出中断标记
        private readonly string _sessionsDir;

        private AIAgent? _agent;
        private AIAgent? _textAgent;
        private AgentSession? _session;
        private FileAccessProvider? _fileAccess;
        private TodoProvider? _todos;
        private readonly StringBuilder _reasoningBuffer = new();
        private readonly StringBuilder _thoughtBuffer = new();
        private readonly System.Collections.Concurrent.ConcurrentQueue<string> _backgroundNotifications = new();

        private const string SystemPromptBase = """
            You are a file-task agent working inside a mission workspace.
            The user gives instructions in plain messages. Decide yourself how to fulfill them:
            inspect files, plan implicitly, then create/modify the deliverables with tools.
            There is no fixed phase workflow — the user drives by giving further instructions.

            Harness
            - Responses are rendered as GitHub-flavored Markdown.
            - All tool paths are relative to the mission root; never escape it.
            - Tool descriptions and parameter schemas are provided by the runtime. Prefer dedicated tools over shell commands; fall back to run_command only when no tool fits.
            - Prefer parallelizing independent tool calls.
            - Do not chain shell commands with separators like `echo "====";` or `printf '---'`; keep output clean.
            - Use the todo tools for multi-step work if helpful; mark items complete with a short reason.

            Tools
            - file_access_read / file_access_read_lines / file_access_ls / file_access_grep: inspect files.
            - file_access_write: create a new file or fully replace an existing one.
            - file_access_replace / file_access_replace_lines: targeted edits; prefer these over full rewrites when changing existing text.
            - todos_add / todos_complete / todos_get_remaining / todos_get_all / todos_remove: task tracking.
            - ask_user: ask the user a question; separate choices with '|' and wait for the answer.
            - fetch: retrieve an http/https URL as readable text (HTML is converted to plain text); user approval required. Use it for public docs/pages, not for local files.
            - run_command: run a shell command in the mission root; the tool description states the actual shell and syntax; dangerous commands require approval.
            - Background output: a running shell returns `shellID` and `shellOutput`. To see output, read the exact `shellOutput` path with the current shell's file command (cat on bash/sh, type on cmd, Get-Content on PowerShell), or use wait_background(shellID). Never build the log path yourself from the shellID or the mission root - the output lives outside the mission root.

            Working in codebases
            - Keep changes consistent with the surrounding structure, naming, and style.
            - Treat unfamiliar files as potential user work; investigate before overwriting or deleting.

            Communication
            - Use clear file paths when referring to files.
            - Keep replies concise and in markdown.

            Constraints
            - Use UTF-8 for all files; keep deliverables inside the mission root.
            - Never bypass user approval for write or dangerous operations.
            """;

        /// <summary>运行时环境信息：日期/平台/任务根目录，帮助模型生成兼容的路径与命令。</summary>
        private string EnvironmentBlock => "\nEnvironment\n"
            + "- Today: " + DateTime.Now.ToString("yyyy-MM-dd") + "\n"
            + "- Platform: " + (OperatingSystem.IsWindows() ? "win32" : OperatingSystem.IsMacOS() ? "darwin" : "linux") + "\n"
            + "- Mission root (native): " + _tools.MissionRoot + "\n"
            + "- Shell working directory: " + _tools.ShellWorkingDirectory + "\n"
            + "- Use the shell working directory form in run_command commands (bash and WSL use different path forms).";

        private string SystemPrompt => SystemPromptBase + EnvironmentBlock;

        private const string TextAgentPrompt = """
            Return your answer as plain markdown text.
            Do not call any tool. Use clear file paths and keep the answer concise.
            """;

        /// <summary>config.json 同目录下的 agent.md 作为用户自定义指令追加到系统提示词。</summary>
        private static string WithAgentMd(string basePrompt)
        {
            try
            {
                var path = SpecMission.Core.State.AppSettings.AgentMdPath;
                if (!File.Exists(path)) return basePrompt;
                var extra = File.ReadAllText(path).Trim();
                return string.IsNullOrEmpty(extra)
                    ? basePrompt
                    : basePrompt + "\n\n## agent.md (user instructions)\n" + extra;
            }
            catch
            {
                return basePrompt;
            }
        }

        public SpecAgent(
            LlmClient llm,
            MissionTools tools,
            Func<AgentEvent, Task> onEvent,
            AgentState? state = null,
            Func<ApprovalRequest, Task<bool>>? onApproval = null,
            string? sessionsDir = null)
        {
            _llm = llm;
            _tools = tools;
            _onEvent = onEvent;
            _onApproval = onApproval;
            _state = state ?? new AgentState();
            _sessionsDir = sessionsDir ?? System.IO.Path.Combine(tools.MissionRoot, "sessions");
            tools.JobStarted += OnBackgroundJobStarted;
            tools.JobFinished += OnBackgroundJobFinished;
        }

        private void OnBackgroundJobFinished(BackgroundShellJob job)
        {
            var text = job.IsRunning
                ? $"<background-result kind=\"shell\" id=\"{job.Id}\" state=\"running\" />"
                : $"<background-result kind=\"shell\" id=\"{job.Id}\" state=\"completed\" command=\"{job.Summary}\" shellOutput=\"{job.ShellOutputPath}\" />";
            _backgroundNotifications.Enqueue(text);
            EmitSafe(new AgentEvent
            {
                Type = AgentEventType.ToolResult,
                Text = CoreText.T("core.bgCompleted", job.Summary, job.ShellOutputPath)
            });
        }

        private void OnBackgroundJobStarted(BackgroundShellJob job) =>
            EmitSafe(new AgentEvent { Type = AgentEventType.ToolResult, Text = CoreText.T("core.bgStarted", job.Summary, job.Id) });

        /// <summary>fire-and-forget 事件回调的兜底：回调异常写入日志，绝不逃逸成未处理异常。</summary>
        private async void EmitSafe(AgentEvent e)
        {
            try { await _onEvent(e).ConfigureAwait(false); }
            catch (Exception ex) { AppLog.Write("event callback failed: " + ex.Message); }
        }

        public event Action<BackgroundShellJob>? JobStarted
        {
            add => _tools.JobStarted += value;
            remove => _tools.JobStarted -= value;
        }

        public event Action<BackgroundShellJob>? JobFinished
        {
            add => _tools.JobFinished += value;
            remove => _tools.JobFinished -= value;
        }

        public IReadOnlyList<BackgroundShellJob> BackgroundJobs => _tools.BackgroundJobs;

        public void StopBackground(string id) => _tools.StopBackground(id);

        public void RemoveBackground(string id) => _tools.RemoveBackground(id);

        public AgentState State => _state;

        /// <summary>Spec（全部工具）/ Plan（只读工具）/ Ask（不用工具）。</summary>
        public string Mode { get; set; } = "Spec";

        /// <summary>UI 提供的新消息：在执行安全点取出并注入当前会话（真·steer）。</summary>
        public Func<string?>? TakeSteer { get; set; }

        private string? TryTakeSteer()
        {
            var steer = TakeSteer?.Invoke();
            if (steer != null) AppLog.Write("steer injected: " + steer);
            return steer;
        }

        /// <summary>把用户在会话区输入的 note 交给模型处理（流式输出映射为 UI 事件）。</summary>
        public async Task SendNoteAsync(string note, CancellationToken ct,
            IReadOnlyList<(byte[] Data, string MediaType)>? images = null)
        {
            if (string.IsNullOrWhiteSpace(note) && (images == null || images.Count == 0)) return;
            await RunAgentAsync(note, ct, stream: true, useTools: true,
                label: CoreText.T("core.you") + note, images: images);
        }

        /// <summary>从 state.json 恢复中断标记。</summary>
        public void RestoreFrom(AgentState s)
        {
            if (s == null) return;
            _state.ExecutionClaim = s.ExecutionClaim;
        }

        /// <summary>state.json 路径，由 UI 设置；用于预写/清除执行 claim。</summary>
        public string? StateFilePath { get; set; }

        private void WriteClaim()
        {
            _state.ExecutionClaim = DateTime.UtcNow.ToString("o");
            if (!string.IsNullOrEmpty(StateFilePath)) SaveState(StateFilePath);
            AppLog.Write("execution claim set");
        }

        private void ClearClaim()
        {
            if (_state.ExecutionClaim == null) return;
            _state.ExecutionClaim = null;
            if (!string.IsNullOrEmpty(StateFilePath)) SaveState(StateFilePath);
            AppLog.Write("execution claim cleared");
        }

        /// <summary>从 state.json 读取一个尚未清除的执行 claim（供 UI 提示「上次执行被中断」）。</summary>
        public static string? ReadClaim(string statePath)
        {
            var state = LoadState(statePath);
            return state?.ExecutionClaim;
        }

        /// <summary>不依赖 agent 实例清除文件中的 claim（用户选择忽略恢复时）。</summary>
        public static void ClearClaimInFile(string statePath)
        {
            var state = LoadState(statePath);
            if (state == null) return;
            state.ExecutionClaim = null;
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(statePath)!);
            File.WriteAllText(statePath, JsonSerializer.Serialize(state, new JsonSerializerOptions { WriteIndented = true }));
        }

        /// <summary>暂停：持久化 state.json。</summary>
        public void SaveState(string path)
        {
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path)!);
            File.WriteAllText(path, JsonSerializer.Serialize(_state, new JsonSerializerOptions { WriteIndented = true }));
        }

        public static AgentState? LoadState(string path)
        {
            if (!File.Exists(path)) return null;
            return JsonSerializer.Deserialize<AgentState>(File.ReadAllText(path));
        }

        // ============ 会话持久化 / 回退 ============

        private string SessionsDir => _sessionsDir;

        /// <summary>把当前会话存成一份快照，最多保留最近 20 份。</summary>
        public async Task SaveSnapshotAsync(string label)
        {
            Directory.CreateDirectory(SessionsDir);
            var snapshot = new SessionSnapshot
            {
                CreatedAtUtc = DateTime.UtcNow.ToString("o"),
                Label = string.IsNullOrWhiteSpace(label) ? "checkpoint" : label
            };
            if (_agent != null && _session != null)
            {
                try
                {
                    snapshot.Session = await _agent.SerializeSessionAsync(_session, null, CancellationToken.None);
                }
                catch (Exception ex)
                {
                    AppLog.Write("snapshot serialize failed: " + ex.Message);
                    await _onEvent(new AgentEvent
                    {
                        Type = AgentEventType.Error,
                        Text = CoreText.T("core.snapshotSerializeFailed") + ex.Message
                    });
                }
            }
            var file = System.IO.Path.Combine(SessionsDir,
                "s-" + DateTime.UtcNow.ToString("yyyyMMdd-HHmmss-fff") + ".json");
            // 根因修复：SerializeSessionAsync 失败时 snapshot.Session 是 default(JsonElement)（ValueKind=Undefined），
            // 直接序列化会在 JsonElementConverter.Write 抛 InvalidOperationException 导致进程退出。
            // 用字典手写 JSON：无会话写 null，有会话 Clone 后写实际内容（Clone 隔离内部 JsonDocument 生命周期）。
            var sessionValue = snapshot.Session.ValueKind == JsonValueKind.Undefined
                ? null : (object)snapshot.Session.Clone();
            var payload = new Dictionary<string, object?>
            {
                ["createdAtUtc"] = snapshot.CreatedAtUtc,
                ["label"] = snapshot.Label,
                ["session"] = sessionValue
            };
            File.WriteAllText(file, JsonSerializer.Serialize(payload), new UTF8Encoding(false));
            AppLog.Write("snapshot saved: " + Path.GetFileName(file) + " label=" + snapshot.Label);
            PruneSnapshots();
        }

        /// <summary>把当前会话归档成 s-NNNN.json，供新会话保留历史。</summary>
        public async Task ArchiveSessionAsync(string sessionId, string archiveDir, IEnumerable<string>? transcript = null)
        {
            Directory.CreateDirectory(archiveDir);
            var snapshot = new SessionSnapshot
            {
                CreatedAtUtc = DateTime.UtcNow.ToString("o"),
                Label = "session " + sessionId
            };
            if (_agent != null && _session != null)
            {
                try
                {
                    snapshot.Session = await _agent.SerializeSessionAsync(_session, null, CancellationToken.None);
                }
                catch (Exception ex)
                {
                    AppLog.Write("archive session serialize failed: " + ex.Message);
                }
            }
            var sessionValue = snapshot.Session.ValueKind == JsonValueKind.Undefined
                ? null : (object)snapshot.Session.Clone();
            var payload = new Dictionary<string, object?>
            {
                ["createdAtUtc"] = snapshot.CreatedAtUtc,
                ["label"] = snapshot.Label,
                ["session"] = sessionValue,
                // ACP 后端的对话不在 MAF 会话里，把 UI 可见记录一并归档，避免归档为空。
                ["transcript"] = transcript?.ToList()
            };
            var file = System.IO.Path.Combine(archiveDir, sessionId + ".json");
            File.WriteAllText(file, JsonSerializer.Serialize(payload), new UTF8Encoding(false));
            AppLog.Write("session archived: " + Path.GetFileName(file));
        }

        /// <summary>开启全新会话：丢弃当前 MAF 会话对象。</summary>
        public async Task StartNewSessionAsync()
        {
            var agent = _agent ?? EnsureAgent();
            _session = await agent.CreateSessionAsync();
            _reasoningBuffer.Clear();
            _thoughtBuffer.Clear();
        }

        /// <summary>快照保留上限：数量 20 份，总字节 20MB（双约束，防止长会话磁盘增长失控）。</summary>
        private const int MaxSnapshotFiles = 20;
        private const long MaxSnapshotBytes = 20L * 1024 * 1024;

        private void PruneSnapshots()
        {
            if (!Directory.Exists(SessionsDir)) return;
            // 按文件名（含时间戳）倒序 = 最新的在前；保留最新，淘汰最旧。
            var files = Directory.EnumerateFiles(SessionsDir, "s-*.json")
                .Select(f => new FileInfo(f))
                .OrderByDescending(f => f.Name)
                .ToList();
            var keep = new List<FileInfo>();
            long total = 0;
            foreach (var f in files)
            {
                if (keep.Count >= MaxSnapshotFiles || total + f.Length > MaxSnapshotBytes)
                    break;
                keep.Add(f);
                total += f.Length;
            }
            var keepNames = keep.Select(f => f.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var f in files)
            {
                if (keepNames.Contains(f.Name)) continue;
                try { f.Delete(); } catch { }
            }
        }

        /// <summary>列出全部快照（按时间倒序），供 UI 显示与回退选择。</summary>
        public static List<SessionSnapshot> ListSnapshots(string sessionsDir)
        {
            if (!Directory.Exists(sessionsDir)) return new List<SessionSnapshot>();
            return Directory.EnumerateFiles(sessionsDir, "s-*.json")
                .OrderByDescending(x => x)
                .Select(SessionSnapshot.Load)
                .Where(x => x != null)
                .Cast<SessionSnapshot>()
                .ToList();
        }

        /// <summary>首次运行时恢复最新快照；失败则返回 false 并创建新会话。</summary>
        private async Task<bool> LoadLatestSessionAsync()
        {
            if (!Directory.Exists(SessionsDir)) return false;
            var latest = Directory.EnumerateFiles(SessionsDir, "s-*.json")
                .OrderByDescending(x => x).FirstOrDefault();
            if (latest == null) return false;
            var snapshot = SessionSnapshot.Load(latest);
            return snapshot != null && await ApplySnapshotAsync(snapshot);
        }

        /// <summary>回退到指定快照，并再存一份新快照作为分支（历史不丢）。</summary>
        public async Task RestoreSnapshotAsync(string path)
        {
            var snapshot = SessionSnapshot.Load(path);
            if (snapshot == null) return;
            if (_agent == null) EnsureAgent();
            if (await ApplySnapshotAsync(snapshot))
                await SaveSnapshotAsync(CoreText.T("core.rollbackTo") + snapshot.Label);
        }

        private async Task<bool> ApplySnapshotAsync(SessionSnapshot snapshot)
            => await RestoreSessionFromAsync(snapshot.Session);

        /// <summary>从序列化的 MAF 会话恢复；无会话（Undefined/Null）或恢复失败都退回新会话。</summary>
        private async Task<bool> RestoreSessionFromAsync(JsonElement serialized)
        {
            if (_agent == null) return false;
            try
            {
                // Undefined（旧格式缺字段）或 Null（无会话时写回的 null）都表示没有可恢复的会话，
                // 必须新建——把 null 传给 DeserializeSessionAsync 会抛"must be a JSON object"。
                var hasSession = serialized.ValueKind is not (JsonValueKind.Undefined or JsonValueKind.Null);
                _session = hasSession
                    ? await _agent.DeserializeSessionAsync(serialized, null, CancellationToken.None)
                    : await _agent.CreateSessionAsync();
                return true;
            }
            catch (Exception ex)
            {
                // 配置/工具变化可能导致反序列化失败：退回新会话。
                AppLog.Write("session restore failed: " + ex.Message);
                _session = await _agent.CreateSessionAsync();
                return true;
            }
        }

        /// <summary>切换到归档会话：恢复其 MAF 会话，对话记录由 UI 从 Transcript 回填。</summary>
        public async Task<bool> RestoreArchivedSessionAsync(ArchivedSession archived)
        {
            if (_agent == null) EnsureAgent();
            var ok = await RestoreSessionFromAsync(archived.Session);
            AppLog.Write("switched to archived session: " + archived.Id);
            return ok;
        }

        // ============ 上下文压缩 ============

        /// <summary>当前会话的近似字符数（4 字符≈1 token，与 UI 的上下文估算一致）。</summary>
        public int EstimateContextChars()
        {
            if (_session == null || !_session.TryGetInMemoryChatHistory(out var messages) || messages == null)
                return 0;
            return messages.Sum(MessageChars);
        }

        private static int MessageChars(ChatMessage m)
            => m.Contents.Sum(c => c switch
            {
                TextContent t => t.Text?.Length ?? 0,
                TextReasoningContent r => r.Text?.Length ?? 0,
                FunctionCallContent f => (f.Name?.Length ?? 0) + 1 + FormatArgs(f.Arguments).Length,
                FunctionResultContent fr => fr.Result?.ToString()?.Length ?? 0,
                _ => 0
            }) + (m.Text?.Length ?? 0);

        private int ContextBudgetChars
        {
            get
            {
                var window = Math.Max(4096, _llm.Config.ContextWindow);
                var output = Math.Min(_llm.Config.MaxTokens, window / 4);
                // 预留 system/工具 schema 与摘要输出空间，目标约 65% 窗口。
                return Math.Max(8000, (int)((window - output) * 4 * 0.65));
            }
        }

        /// <summary>运行前自动压缩：超过预算 80% 时按配置的优选方式压缩。</summary>
        private async Task CompactIfNeeded(CancellationToken ct)
        {
            var chars = EstimateContextChars();
            if (chars < ContextBudgetChars * 0.8) return;
            var result = await CompactAsync(_llm.Config.CompactionMode, ct);
            AppLog.Write($"auto compaction triggered mode={_llm.Config.CompactionMode} chars={chars} budget={ContextBudgetChars} result={result.Message}");
        }

        /// <summary>
        /// 压缩当前会话。可靠性优先：先写快照；按 mode 选择规则/模型；模型摘要用「当前模型」分块 map-reduce，
        /// 不依赖已耗尽额度的旧模型；任何失败都回滚到原历史或回退到规则，绝不破坏会话。
        /// </summary>
        public async Task<CompactionResult> CompactAsync(CompactionMode mode, CancellationToken ct = default)
        {
            var result = new CompactionResult();
            if (_agent == null) EnsureAgent();
            if (_session == null || !_session.TryGetInMemoryChatHistory(out var original) || original == null)
            {
                result.Message = CoreText.T("core.compactNoSession");
                return result;
            }

            result.BeforeMessages = original.Count;
            result.BeforeChars = original.Sum(MessageChars);
            var budget = ContextBudgetChars;
            if (result.BeforeChars <= budget)
            {
                result.Message = CoreText.T("core.compactNotNeeded");
                return result;
            }

            try
            {
                await SaveSnapshotAsync(CoreText.T("core.compactBefore"));

                List<ChatMessage> compacted;
                string method;
                if (mode == CompactionMode.Model)
                {
                    // 模型优先：直接分块摘要；失败/无结果时回退到规则（保证可用性，模型额度耗尽也能压）。
                    List<ChatMessage>? summarized = null;
                    try { summarized = await SummarizeInChunksAsync(original, budget, ct).ConfigureAwait(false); }
                    catch (Exception ex) { AppLog.Write("model compaction failed, fallback to rules: " + ex.Message); }
                    if (summarized != null) { compacted = summarized; method = "map-reduce"; }
                    else { compacted = await CompactByRules(original, ct).ConfigureAwait(false); method = "deterministic"; }
                }
                else
                {
                    // 规则先行（auto / deterministic）：MAF 内置，按 token 预算淘汰旧工具结果与截断。
                    compacted = await CompactByRules(original, ct).ConfigureAwait(false);
                    method = "deterministic";
                    // auto 且仍超限：用当前模型分块摘要（map → reduce）；模型失败则保留规则结果，不整体回滚。
                    if (mode == CompactionMode.Auto && compacted.Sum(MessageChars) > budget)
                    {
                        try
                        {
                            var summarized = await SummarizeInChunksAsync(compacted, budget, ct).ConfigureAwait(false);
                            if (summarized != null) { compacted = summarized; method = "map-reduce"; }
                        }
                        catch (Exception ex) { AppLog.Write("model compaction failed, keeping rule result: " + ex.Message); }
                    }
                }

                var afterChars = compacted.Sum(MessageChars);
                if (compacted.Count >= result.BeforeMessages && afterChars >= result.BeforeChars)
                {
                    result.Message = CoreText.T("core.compactNoGain");
                    return result;
                }

                _session.SetInMemoryChatHistory(compacted);
                // 写回磁盘快照，确保重启 / 回退后仍是压缩后的会话。
                await SaveSnapshotAsync(CoreText.T("core.compactAfter", method));
                result.Compacted = true;
                result.Method = method;
                result.AfterMessages = compacted.Count;
                result.AfterChars = afterChars;
                result.Message = CoreText.T("core.compactDone", method, result.BeforeMessages,
                    compacted.Count, result.BeforeChars, afterChars);
                await _onEvent(new AgentEvent { Type = AgentEventType.Thought, Text = result.Message });
                AppLog.Write("compaction ok " + result.Message);
            }
            catch (Exception ex)
            {
                // 失败时恢复原历史；压缩前快照仍在，可手动回退。
                try { _session.SetInMemoryChatHistory(original); } catch { }
                result.Message = CoreText.T("core.compactFailed", ex.Message);
                AppLog.Write("compaction failed: " + ex.Message);
            }
            return result;
        }

        /// <summary>无模型规则压缩：MAF 内置策略淘汰旧工具结果并截断，不调用模型。</summary>
        private async Task<List<ChatMessage>> CompactByRules(List<ChatMessage> messages, CancellationToken ct)
        {
            var strategy = new ContextWindowCompactionStrategy(
                Math.Max(4096, _llm.Config.ContextWindow), _llm.Config.MaxTokens, 0.5, 0.8);
            return (await CompactionProvider.CompactAsync(strategy, messages, NullLogger.Instance, ct)
                .ConfigureAwait(false)).ToList();
        }

        /// <summary>把历史分块交给当前模型摘要，必要时再 reduce 一遍；失败返回 null（调用方保留原历史）。</summary>
        private async Task<List<ChatMessage>?> SummarizeInChunksAsync(List<ChatMessage> messages, int budget, CancellationToken ct)
        {
            const string prompt = "Summarize this conversation fragment for a continuing agent. " +
                "Keep only: user instructions/preferences, decisions, file paths, task progress, pending actions, " +
                "and key facts needed to continue. Output a concise bullet list. Do not answer questions in the fragment.";
            var tailCount = Math.Min(8, messages.Count);
            var tail = messages.Skip(messages.Count - tailCount).ToList();
            var older = messages.Take(messages.Count - tailCount).ToList();
            if (older.Count == 0) return null;

            var chunkChars = Math.Max(2000, budget / 3);
            var summaries = new List<string>();
            foreach (var chunk in SplitByChars(older, chunkChars))
            {
                var text = string.Join("\n", chunk.Select(DescribeMessage));
                if (text.Length == 0) continue;
                var options = _llm.CreateChatOptions();
                options.MaxOutputTokens = Math.Min(1500, Math.Max(256, _llm.Config.MaxTokens));
                var response = await EnsureTextAgent().RunAsync(
                    prompt + "\n\n--- fragment ---\n" + text, null,
                    new ChatClientAgentRunOptions(options), ct).ConfigureAwait(false);
                var summary = response.Text?.Trim();
                if (!string.IsNullOrEmpty(summary)) summaries.Add(summary!);
                ct.ThrowIfCancellationRequested();
            }
            if (summaries.Count == 0) return null;

            var merged = string.Join("\n", summaries);
            if (merged.Length > budget / 2 && summaries.Count > 1)
            {
                var options = _llm.CreateChatOptions();
                options.MaxOutputTokens = Math.Min(1500, Math.Max(256, _llm.Config.MaxTokens));
                var response = await EnsureTextAgent().RunAsync(
                    "Merge these summaries into one concise bullet list (no duplicates):\n" + merged,
                    null, new ChatClientAgentRunOptions(options), ct).ConfigureAwait(false);
                if (!string.IsNullOrEmpty(response.Text)) merged = response.Text!.Trim();
            }
            if (merged.Length > budget / 2) merged = merged.Substring(0, budget / 2) + "\n... [truncated]";

            var summaryMessage = new ChatMessage(ChatRole.User,
                "[Compacted context — background summary, not a new user instruction]\n" + merged);
            summaryMessage.AdditionalProperties!["_is_summary"] = true;
            var result = new List<ChatMessage> { summaryMessage };
            result.AddRange(tail);
            return result;
        }

        private static List<List<ChatMessage>> SplitByChars(List<ChatMessage> messages, int chunkChars)
        {
            var chunks = new List<List<ChatMessage>>();
            var current = new List<ChatMessage>();
            var size = 0;
            foreach (var m in messages)
            {
                var n = MessageChars(m);
                if (current.Count > 0 && size + n > chunkChars)
                {
                    chunks.Add(current);
                    current = new List<ChatMessage>();
                    size = 0;
                }
                current.Add(m);
                size += n;
            }
            if (current.Count > 0) chunks.Add(current);
            return chunks;
        }

        private static string DescribeMessage(ChatMessage m)
        {
            var role = m.Role == ChatRole.User ? "User" : m.Role == ChatRole.Assistant ? "Assistant" : m.Role.Value;
            var sb = new StringBuilder(role + ": ");
            foreach (var c in m.Contents)
            {
                switch (c)
                {
                    case TextContent t:
                        sb.AppendLine(t.Text);
                        break;
                    case FunctionCallContent f:
                        sb.AppendLine("tool_call " + f.Name + "(" + FormatArgs(f.Arguments) + ")");
                        break;
                    case FunctionResultContent fr:
                        var result = fr.Result?.ToString() ?? "";
                        sb.AppendLine("tool_result: " + (result.Length > 800 ? result.Substring(0, 800) + "…" : result));
                        break;
                    // 推理内容不进入摘要，避免把思维链当事实。
                }
            }
            return sb.ToString();
        }

        /// <summary>
        /// 注册工具：文件读写/待办用 MAF 内置 provider，ask_user 与 run_command 保持自定义；
        /// 写操作与危险命令的审批仍走 UI 内联交互（与 MAF 无关）。
        /// </summary>
        private AIAgent EnsureAgent()
        {
            if (_agent != null) return _agent;

            var isPlan = string.Equals(Mode, "Plan", StringComparison.OrdinalIgnoreCase);
            var store = new FileSystemAgentFileStore(_tools.MissionRoot);
            _fileAccess = new FileAccessProvider(store, new FileAccessProviderOptions
            {
                DisableReadOnlyToolApproval = true,
                DisableWriteTools = isPlan
            });
            _todos = new TodoProvider(new TodoProviderOptions());

            var tools = new List<AITool>
            {
                AIFunctionFactory.Create(
                    (Func<string, string, Task<string>>)_tools.AskUser,
                    new AIFunctionFactoryOptions { Name = "ask_user", Description = CoreText.T("core.askUser") }),
                new ApprovalRequiredAIFunction(AIFunctionFactory.Create(
                    (Func<string, Task<string>>)(url => _tools.Fetch(url)),
                    new AIFunctionFactoryOptions
                    {
                        Name = "fetch",
                        Description = "Fetch an http/https URL and return readable text (HTML is converted to plain text, max 20000 chars). Requires user approval. Use for public docs/pages; never use it to read local files."
                    }))
            };
            if (!isPlan)
            {
                var commandDescription = "Run a shell command in the mission root. " + _tools.ShellDescription +
                    " Shell working directory: " + _tools.ShellWorkingDirectory +
                    ". Use that path form in commands. Shell startup may take several seconds; timeouts below 20s are raised to 20s. Dangerous commands require user approval.";
                tools.Add(new ApprovalRequiredAIFunction(AIFunctionFactory.Create(
                    (Func<string, int, Task<string>>)((cmd, timeout) => _tools.RunCommand(cmd, timeout)),
                    new AIFunctionFactoryOptions { Name = "run_command", Description = commandDescription })));
                tools.Add(new ApprovalRequiredAIFunction(AIFunctionFactory.Create(
                    (Func<string, Task<string>>)(cmd => _tools.RunCommand(cmd, 1, default, background: true)),
                    new AIFunctionFactoryOptions
                    {
                        Name = "run_command_background",
                        Description = "Start a long-running command in the background and return immediately with shellID. " + commandDescription
                    })));
                tools.Add(AIFunctionFactory.Create(
                    (Func<string, int, Task<string>>)((id, seconds) => _tools.WaitBackground(id, seconds)),
                    new AIFunctionFactoryOptions
                    {
                        Name = "wait_background",
                        Description = "Wait up to `seconds` (1-270) for a background shell to finish; returns status and output tail. Use shellID from run_command/run_command_background."
                    }));
                tools.Add(AIFunctionFactory.Create(
                    (Func<string, string>)(id => _tools.CancelBackground(id)),
                    new AIFunctionFactoryOptions
                    {
                        Name = "cancel_background",
                        Description = "Cancel a running background shell by shellID."
                    }));
            }

            _agent = _llm.CreateAgent(WithAgentMd(SystemPrompt), tools, "SpecAgent",
                new AIContextProvider[] { _fileAccess, _todos });
            return _agent;
        }

        public void Dispose()
        {
            _tools.JobStarted -= OnBackgroundJobStarted;
            _tools.JobFinished -= OnBackgroundJobFinished;
            _fileAccess?.Dispose();
            _fileAccess = null;
            _todos?.Dispose();
            _todos = null;
            _session = null;
            _agent = null;
            _textAgent = null;
            _tools.Dispose(); // 停止所有后台 shell 子进程，避免遗留
        }

        /// <summary>压缩/Ask 模式用无工具 agent，避免模型用工具代替正文输出。</summary>
        private AIAgent EnsureTextAgent()
        {
            return _textAgent ??= _llm.CreateAgent(WithAgentMd(TextAgentPrompt + EnvironmentBlock), null, "SpecTextAgent");
        }

        private async Task<AIContent> ApproveAsync(ToolApprovalRequestContent request)
        {
            if (request.ToolCall is not FunctionCallContent call) return request.CreateResponse(true);
            var tool = call.Name ?? "tool";
            var args = FormatArgs(call.Arguments);
            // 审批面板要显示真正交给 shell 的命令 / URL，而不是整坨 JSON 参数。
            var description = ApprovalDescription(tool, call.Arguments, args);
            var verdict = PermissionPolicy.Evaluate(tool, call.Arguments, _tools.MissionRoot,
                _tools.ShellWorkingDirectory, _tools.ShellName);
            bool ok;
            if (verdict.Decision == PermissionDecision.Deny)
                ok = false;
            else if (verdict.Decision == PermissionDecision.Allow)
                ok = true;
            else
                ok = _onApproval == null || await _onApproval(new ApprovalRequest
                {
                    Tool = tool, Description = description, Category = verdict.Category,
                    Reason = verdict.Reason, RuleKey = verdict.RuleKey
                });
            var prefix = verdict.Decision switch
            {
                PermissionDecision.Deny => CoreText.T("core.permDenied"),
                PermissionDecision.Allow => CoreText.T("core.permAutoApproved"),
                _ => ok ? CoreText.T("core.permApproved") : CoreText.T("core.permRejected")
            };
            await _onEvent(new AgentEvent
            {
                Type = AgentEventType.Thought,
                Text = prefix + " (" + verdict.Category + ": " + verdict.Reason + "): " + tool + " " + args
            });
            AppLog.Write($"permission tool={tool} decision={verdict.Decision} category={verdict.Category} reason={verdict.Reason}");
            return request.CreateResponse(ok);
        }

        /// <summary>工具参数显示用：不把 &gt; &amp; 等字符转成 \uXXXX，便于阅读。</summary>
        private static string FormatArgs(object? args) => args == null
            ? ""
            : JsonSerializer.Serialize(args, new JsonSerializerOptions
            {
                Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
            });

        /// <summary>审批描述：run_command 取 cmd、fetch 取 url，其余工具显示完整参数。</summary>
        private string ApprovalDescription(string tool, object? rawArgs, string formattedArgs)
        {
            if (rawArgs is System.Collections.Generic.IDictionary<string, object?> dict)
            {
                if (string.Equals(tool, "run_command", StringComparison.Ordinal) &&
                    dict.TryGetValue("cmd", out var cmd) && cmd != null)
                    return "[" + _tools.ShellName + "] " + (cmd.ToString() ?? formattedArgs);
                if (string.Equals(tool, "fetch", StringComparison.Ordinal) &&
                    dict.TryGetValue("url", out var url) && url != null)
                    return "[fetch] " + (url.ToString() ?? formattedArgs);
            }
            return formattedArgs;
        }

        private string Clean(string? text)
        {
            return _llm.Config.StripInlineThinking
                ? TextSanitizer.StripInlineThinking(text)
                : (text ?? "").Trim();
        }

        /// <summary>
        /// 把一种内容映射为 UI 事件。推理单独发 Reasoning，正文发 Thought；
        /// 不依赖模型具备思考能力（没有 Reasoning 内容时行为不变）。
        /// </summary>
        private async Task EmitContentAsync(AIContent content, string thoughtId = "", string reasoningId = "")
        {
            switch (content)
            {
                case FunctionCallContent call:
                {
                    var args = FormatArgs(call.Arguments);
                    await _onEvent(new AgentEvent { Type = AgentEventType.ToolCall, Tool = call.Name ?? "", Args = args });
                    break;
                }
                case FunctionResultContent result:
                    if (result.Exception != null)
                        await _onEvent(new AgentEvent { Type = AgentEventType.Error, Text = "tool " + result.CallId + ": " + result.Exception.Message });
                    await _onEvent(new AgentEvent { Type = AgentEventType.ToolResult, Text = result.Result?.ToString() ?? "" });
                    break;
                case TextReasoningContent reasoning when !string.IsNullOrEmpty(reasoning.Text):
                    _reasoningBuffer.Append(reasoning.Text);
                    // 推理先流式到达，UI 把同一 StreamId 的片段合并成一块。
                    await _onEvent(new AgentEvent
                    {
                        Type = AgentEventType.Reasoning,
                        Text = reasoning.Text,
                        StreamId = reasoningId
                    });
                    break;
                case TextContent text when !string.IsNullOrEmpty(text.Text):
                    _thoughtBuffer.Append(text.Text);
                    // 正文流式输出：同一 StreamId 的片段在 UI 合并为一条，可看到逐步增长。
                    await _onEvent(new AgentEvent
                    {
                        Type = AgentEventType.Thought,
                        Text = text.Text,
                        StreamId = thoughtId
                    });
                    break;
            }
        }

        private async Task EmitResponseAsync(AgentResponse response)
        {
            var hasTextContent = false;
            foreach (var message in response.Messages)
            {
                foreach (var content in message.Contents)
                {
                    if (content is TextContent tc && !string.IsNullOrEmpty(tc.Text)) hasTextContent = true;
                    if (content is ToolApprovalRequestContent) continue;
                    await EmitContentAsync(content);
                }
            }
            // 某些兼容后端只给 Text 而不给 TextContent（或反之），两者都不依赖思考内容。
            if (!hasTextContent && !string.IsNullOrEmpty(response.Text))
                _thoughtBuffer.Append(response.Text);
        }

        /// <summary>调用 agent，处理工具审批，并把更新映射为 UI 事件；返回清洗后的最终文本。</summary>
        /// <summary>把文本与可选图片组装成一条用户消息（图片仅在模型支持时附加）。</summary>
        private ChatMessage BuildUserMessage(string text, IReadOnlyList<(byte[] Data, string MediaType)>? images)
        {
            if (images == null || images.Count == 0 || !_llm.Config.SupportsImageInput)
                return new ChatMessage(ChatRole.User, text);
            var contents = new List<AIContent> { new TextContent(text) };
            foreach (var img in images)
                contents.Add(new DataContent(img.Data, img.MediaType));
            return new ChatMessage(ChatRole.User, contents);
        }

        private async Task<string> RunAgentAsync(string prompt, CancellationToken ct, bool stream, bool useTools = true,
            string? label = null, IReadOnlyList<(byte[] Data, string MediaType)>? images = null)
        {
            var wantTools = useTools && !string.Equals(Mode, "Ask", StringComparison.OrdinalIgnoreCase)
                && _llm.Config.SupportsToolCalls;
            var agent = wantTools ? EnsureAgent() : EnsureTextAgent();
            if (_session == null && !await LoadLatestSessionAsync())
                _session = await agent.CreateSessionAsync();
            // 切换模型后旧会话可能超出新窗口：运行前按当前窗口压缩（不依赖旧模型额度）。
            if (wantTools)
                await CompactIfNeeded(ct);
            var runOptions = new ChatClientAgentRunOptions(_llm.CreateChatOptions());
            var text = new StringBuilder();
            _reasoningBuffer.Clear();
            _thoughtBuffer.Clear();
            // 后台命令完成通知作为合成用户消息，在下一次运行时喂回会话。
            var effectivePrompt = prompt;
            var notes = new StringBuilder();
            while (_backgroundNotifications.TryDequeue(out var note)) notes.AppendLine(note);
            if (notes.Length > 0) effectivePrompt = prompt + "\n" + notes;

            AppLog.Write($"agent run start useTools={useTools} prompt={prompt.Replace('\n', ' ')}");
            WriteClaim();
            try
            {
            var runId = Guid.NewGuid().ToString("N");
            var thoughtId = runId + "-t";
            var reasoningId = runId + "-r";

            if (stream)
            {
                // 审批后模型可能继续调用需审批工具，必须循环回应直到没有新的审批请求。
                object nextInput = BuildUserMessage(effectivePrompt, images);
                var steers = 0;
                var approvalRounds = 0;
                while (true)
                {
                    if (approvalRounds >= MaxApprovalRounds)
                    {
                        await _onEvent(new AgentEvent
                        {
                            Type = AgentEventType.Error,
                            Text = CoreText.T("core.approvalRoundsLimit", MaxApprovalRounds)
                        });
                        AppLog.Write("approval rounds limit reached, stopping turn");
                        break;
                    }
                    var approvals = new List<ToolApprovalRequestContent>();
                    string? pendingSteer = null;
                    var updates = nextInput is string textPrompt
                        ? agent.RunStreamingAsync(textPrompt, _session, runOptions, ct)
                        : agent.RunStreamingAsync((ChatMessage)nextInput, _session, runOptions, ct);
                    await foreach (var update in updates.ConfigureAwait(false))
                    {
                        var emittedText = false;
                        foreach (var content in update.Contents)
                        {
                            if (content is ToolApprovalRequestContent request) { approvals.Add(request); continue; }
                            if (content is TextContent tc && !string.IsNullOrEmpty(tc.Text)) emittedText = true;
                            await EmitContentAsync(content, thoughtId, reasoningId);
                        }
                        // 某些兼容后端只给 Text 不给 TextContent。
                        if (!emittedText && !string.IsNullOrEmpty(update.Text))
                            await _onEvent(new AgentEvent
                            {
                                Type = AgentEventType.Thought,
                                Text = update.Text,
                                StreamId = thoughtId
                            });
                        text.Append(update.Text);
                        // 安全点：流式块之间发现 steer，停止本轮生成，下一条消息继续。
                        if (approvals.Count == 0)
                        {
                            var steer = TryTakeSteer();
                            if (steer != null) { pendingSteer = steer; break; }
                        }
                    }
                    // steer 优先于继续本轮；审批请求先回应，避免工具被拒。
                    if (pendingSteer != null && approvals.Count == 0 && steers < 8)
                    {
                        steers++;
                        await _onEvent(new AgentEvent { Type = AgentEventType.Thought, Text = "You: " + pendingSteer });
                        nextInput = new ChatMessage(ChatRole.User, pendingSteer);
                        continue;
                    }
                    if (approvals.Count == 0) break;
                    approvalRounds++;
                    var replies = new List<AIContent>();
                    foreach (var request in approvals) replies.Add(await ApproveAsync(request));
                    nextInput = new ChatMessage(ChatRole.User, replies);
                }
            }
            else
            {
                var response = await agent.RunAsync(BuildUserMessage(effectivePrompt, images), _session, runOptions, ct).ConfigureAwait(false);
                var approvalRounds = 0;
                while (true)
                {
                    if (approvalRounds >= MaxApprovalRounds)
                    {
                        await _onEvent(new AgentEvent
                        {
                            Type = AgentEventType.Error,
                            Text = CoreText.T("core.approvalRoundsLimit", MaxApprovalRounds)
                        });
                        AppLog.Write("approval rounds limit reached, stopping turn");
                        break;
                    }
                    var approvals = response.Messages
                        .SelectMany(m => m.Contents)
                        .OfType<ToolApprovalRequestContent>()
                        .ToList();
                    if (approvals.Count == 0) break;
                    approvalRounds++;
                    var replies = new List<AIContent>();
                    foreach (var request in approvals) replies.Add(await ApproveAsync(request));
                    response = await agent.RunAsync(new ChatMessage(ChatRole.User, replies), _session, runOptions, ct).ConfigureAwait(false);
                }
                var steers = 0;
                string? steer;
                while ((steer = TryTakeSteer()) != null && steers < 8)
                {
                    steers++;
                    await _onEvent(new AgentEvent { Type = AgentEventType.Thought, Text = "You: " + steer });
                    await EmitResponseAsync(response);
                    text.Append(response.Text);
                    response = await agent.RunAsync(new ChatMessage(ChatRole.User, steer), _session, runOptions, ct).ConfigureAwait(false);
                }
                await EmitResponseAsync(response);
                text.Append(response.Text);
            }
            // 每轮结束后留一份快照，供重启恢复与历史回退。
            if (useTools)
            {
                var oneLine = prompt.Replace('\n', ' ').Trim();
                var snippet = oneLine.Length <= 40 ? oneLine : oneLine.Substring(0, 40) + "…";
                await SaveSnapshotAsync(label ?? snippet);
            }

            AppLog.Write($"agent run end textChars={text.Length}");
            // 正文/推理已在流式过程中逐块发出（UI 按 StreamId 合并），这里不再重复发。
            return Clean(text.ToString());
            }
            finally
            {
                // 正常结束/失败/用户取消都清除 claim；进程崩溃（未走到 finally）保留供恢复提示。
                ClearClaim();
            }
        }
    }
}
