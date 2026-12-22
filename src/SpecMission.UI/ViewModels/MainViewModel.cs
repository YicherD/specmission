using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Reactive;
using System.Reactive.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using ReactiveUI;
using SpecMission.Core.Acp;
using SpecMission.Core.Agent;
using SpecMission.Core.Llm;
using SpecMission.Core.Mission;
using SpecMission.Core.State;
using SpecMission.UI.Localization;
using SpecMission.UI.Views;

namespace SpecMission.UI.ViewModels
{
    /// <summary>
    /// 主 ViewModel：当前 Mission、单个文档、文件树、Agent 日志与状态。
    /// 简化为单线程模型（UI 直接驱动）。
    /// </summary>
    public class MainViewModel : ReactiveObject, IAcpHost
    {
        private const int MaxHistory = 20;

        private readonly MissionManager _missions;
        private Core.State.AppSettings _settings;
        private AcpClient? _acpClient;
        private string? _acpSessionId;
        private string _currentSessionId = "";
        private List<ConfigOptionValue> _acpModelOptions = new();
        private string _acpSelectedModel = "opencode/big-pickle";

        private MissionPaths? _currentMission;
        private SpecAgent? _agent;
        private CancellationTokenSource? _cts;
        private readonly ConcurrentQueue<AgentEvent> _pendingEvents = new();
        private Core.Agent.LoopGuard _loopGuard = new(true, 10, 5);
        private string _lastRunInput = "";
        private readonly ConcurrentQueue<string> _steerQueue = new();
        private TaskCompletionSource<bool>? _pendingApproval;
        private string _pendingApprovalTool = "";
        private string _pendingApprovalRule = "";
        private TaskCompletionSource<string>? _pendingQuestion;
        private readonly ConcurrentQueue<string> _changedPaths = new();
        private readonly Dictionary<string, DateTime> _suppressUntil = new(StringComparer.OrdinalIgnoreCase);
        private readonly object _suppressLock = new();
        private readonly DispatcherTimer _logTimer;
        private readonly DispatcherTimer _watchTimer;
        private readonly DispatcherTimer _jobTimer;
        private readonly DispatcherTimer _pollTimer; // UNC/WSL 下 watcher 不可靠，1s 轮询兜底
        private readonly HashSet<string> _treeSnapshot = new(StringComparer.OrdinalIgnoreCase);
        private (DateTime Utc, long Length)? _docStamp;
        private FileSystemWatcher? _watcher;

        public MainViewModel()
        {
            _missions = new MissionManager();
            _settings = Core.State.AppSettings.Load();
            _settings.ApplyActiveProvider();
            _loopGuard = new Core.Agent.LoopGuard(_settings.Ui.LoopGuardEnabled,
                _settings.Ui.LoopToolRepeat, _settings.Ui.LoopTextRepeat);

            AgentLog = new AgentLogViewModel();
            AgentLog.ReasoningCollapsed = _settings.Ui.ReasoningCollapsed;
            AgentLog.EntryAdded += text => LastLogLine = text;
            _logTimer = new DispatcherTimer(TimeSpan.FromMilliseconds(80), DispatcherPriority.Normal, FlushLogEvents);
            _logTimer.Start();
            _watchTimer = new DispatcherTimer(TimeSpan.FromMilliseconds(300), DispatcherPriority.Normal, OnWorkspaceChanged)
            {
                IsEnabled = false
            };
            _jobTimer = new DispatcherTimer(TimeSpan.FromSeconds(1), DispatcherPriority.Normal, OnJobTick)
            {
                IsEnabled = false
            };
            _pollTimer = new DispatcherTimer(TimeSpan.FromSeconds(1), DispatcherPriority.Normal, OnPollTick)
            {
                IsEnabled = false
            };

            RebuildRecentDocuments();

            CreateNewCommand = ReactiveCommand.CreateFromTask(() => CreateNewAsync());
            OpenHistoryCommand = ReactiveCommand.Create(OpenHistory);
            SendNoteCommand = ReactiveCommand.CreateFromTask<string>(SendNoteAsync);
            CloseMissionCommand = ReactiveCommand.Create(CloseMission);
            QuickActionCommand = ReactiveCommand.CreateFromTask<Core.State.QuickAction>(RunQuickActionAsync);
            RollbackCommand = ReactiveCommand.CreateFromTask<SessionSnapshot>(RollbackToAsync);
            NewSessionCommand = ReactiveCommand.CreateFromTask(NewSessionAsync);
            SwitchSessionCommand = ReactiveCommand.CreateFromTask<Core.Agent.ArchivedSession>(SwitchToSessionAsync);
            StopCommand = ReactiveCommand.Create(Stop);

            // ReactiveUI 命令异常若无人处理会冒泡成 UnhandledErrorException 终止进程。
            // 统一订阅 ThrownExceptions：写日志 + 会话 Error 事件，绝不让它逃逸。
            foreach (var cmd in new ReactiveUI.IHandleObservableErrors[]
            {
                CreateNewCommand, OpenHistoryCommand, SendNoteCommand, CloseMissionCommand,
                QuickActionCommand, RollbackCommand, NewSessionCommand, SwitchSessionCommand, StopCommand
            })
                cmd.ThrownExceptions.Subscribe(OnCommandThrown);

            Core.State.AppSettings.ConfigChanged += OnConfigChanged;
            SpecMission.UI.App.ThemeChanged += OnThemeChanged;
        }

        /// <summary>主题切换后刷新目录树文字画刷（节点颜色来自主题资源，不是硬编码）。</summary>
        private void OnThemeChanged()
        {
            foreach (var node in AllNodes(FileTree)) node.RefreshTheme();
        }

        /// <summary>命令内部异常的最终兜底：写日志 + 会话 Error 事件，避免进程崩溃。</summary>
        private void OnCommandThrown(Exception ex)
        {
            Core.State.AppLog.Write("command thrown: " + ex);
            AgentLog.Append(new AgentEvent
            {
                Type = AgentEventType.Error,
                Text = CoreText.T("ui.errorPrefix") + ex.Message
            });
            StatusText = "Error: " + ex.Message;
        }

        /// <summary>fire-and-forget 异步调用的统一包装：异常写入日志，绝不逃逸成未处理异常。</summary>
        private static async void FireAndForget(Func<Task> action, string label)
        {
            try { await action().ConfigureAwait(false); }
            catch (Exception ex) { Core.State.AppLog.Write(label + " failed: " + ex); }
        }

        private static async void FireAndForget(Task task, string label)
        {
            try { await task.ConfigureAwait(false); }
            catch (Exception ex) { Core.State.AppLog.Write(label + " failed: " + ex); }
        }

        // ============ 可观察属性 ============
        private MissionPaths? _currentMissionField;
        public MissionPaths? CurrentMission
        {
            get => _currentMissionField;
            private set
            {
                this.RaiseAndSetIfChanged(ref _currentMissionField, value, nameof(CurrentMission));
                this.RaisePropertyChanged(nameof(HasOpenMission));
            }
        }

        public event Action? LogFlushed;
        public event Action? SettingsReloaded;

        public Core.State.UiSettings Ui => _settings.Ui;

        // ACP 模式下：从 opencode 的 model config option 派生 provider/model 列表。
        // option value 形如 "my_agnes/agnes-2.5-flash"，按第一个 '/' 拆分。
        private static string AcpProviderOf(string full) => full.Contains('/') ? full.Split('/')[0] : full;
        private static string AcpModelOf(string full) => full.Contains('/') ? full[(full.IndexOf('/') + 1)..] : full;

        /// <summary>Provider/Model 统一选项列表（ACP 用 agent 上报的 model option，Builtin 用配置里的 provider×model）。</summary>
        public IList<ProviderModelOption> ProviderModelOptions => (UseAcp
            ? _acpModelOptions.Select(o => new ProviderModelOption(AcpProviderOf(o.Value), AcpModelOf(o.Value)))
            : _settings.Providers.SelectMany(p => p.Models.Select(m => new ProviderModelOption(p.Name, m))))
            .GroupBy(o => o.Display).Select(g => g.First()).ToList();

        public static IList<string> AgentModes => new List<string> { "Spec", "Plan", "Ask" };
        public static IList<string> ThinkingLevels => new List<string> { "None", "Low", "Medium", "High", "ExtraHigh" };

        public ProviderModelOption? SelectedProviderModel
        {
            get
            {
                var provider = UseAcp ? AcpProviderOf(_acpSelectedModel) : _settings.ActiveProvider;
                var model = UseAcp ? AcpModelOf(_acpSelectedModel) : _settings.ActiveModel;
                return ProviderModelOptions.FirstOrDefault(o => o.Provider == provider && o.Model == model)
                       ?? ProviderModelOptions.FirstOrDefault();
            }
            set
            {
                if (value == null) return;
                var full = value.Display;
                if (UseAcp)
                {
                    if (string.Equals(_acpSelectedModel, full, StringComparison.OrdinalIgnoreCase)) return;
                    SetAcpModel(full);
                }
                else
                {
                    if (_settings.ActiveProvider == value.Provider && _settings.ActiveModel == value.Model) return;
                    _settings.ActiveProvider = value.Provider;
                    _settings.ActiveModel = value.Model;
                    ApplySelections();
                }
                this.RaisePropertyChanged(nameof(SelectedProviderModel));
            }
        }

        /// <summary>切换 ACP agent 的 model（写入 session 并更新下拉框状态）。</summary>
        private void SetAcpModel(string fullValue)
        {
            _acpSelectedModel = fullValue;
            var server = CurrentAcpServer;
            if (server != null) { server.Model = fullValue; SaveSettings(); } // 持久化到当前 server 配置
            var client = _acpClient;
            var sid = _acpSessionId;
            if (client != null && sid != null)
                FireAndForget(async () => await client.SetConfigOptionAsync(sid, "model", fullValue, CancellationToken.None), "set ACP model");
            // ACP 模型切换后重置用量估算并刷新显示（ACP 协议不暴露真实用量，只能从 0 重新累计）。
            if (UseAcp) ResetContextEstimate();
            this.RaisePropertyChanged(nameof(SelectedProviderModel));
            this.RaisePropertyChanged(nameof(ProviderModelOptions));
            Core.State.AppLog.Write("ACP model selected: " + fullValue);
        }

        public string SelectedMode
        {
            get => _settings.AgentMode;
            set
            {
                if (_settings.AgentMode == value) return;
                _settings.AgentMode = value;
                ApplySelections();
                this.RaisePropertyChanged(nameof(SelectedMode));
            }
        }

        public string SelectedThinking
        {
            get => _settings.ThinkingLevel;
            set
            {
                if (_settings.ThinkingLevel == value) return;
                _settings.ThinkingLevel = value;
                ApplySelections();
                this.RaisePropertyChanged(nameof(SelectedThinking));
            }
        }

        private void ApplySelections()
        {
            _settings.ApplyActiveProvider();
            SaveSettings();
            ResetAgent(); // 下次使用时按新配置重建
            ResetContextEstimate(); // 切换后按新 ContextWindow 立即刷新用量标签
            CancelRunning();
            CancelPendingInteractions();
            StatusText = "Configuration applied";
            this.RaisePropertyChanged(nameof(SupportsImageInput));
            this.RaisePropertyChanged(nameof(ProviderModelOptions));
            this.RaisePropertyChanged(nameof(SelectedProviderModel));
        }

        /// <summary>配置窗口保存后即时重载，无需重启。</summary>
        private void OnConfigChanged()
        {
            _settings = Core.State.AppSettings.Load();
            _settings.ApplyActiveProvider();
            _loopGuard = new Core.Agent.LoopGuard(_settings.Ui.LoopGuardEnabled,
                _settings.Ui.LoopToolRepeat, _settings.Ui.LoopTextRepeat);
            AgentLog.ReasoningCollapsed = _settings.Ui.ReasoningCollapsed;
            ResetAgent();
            UiText.Instance.SetLanguage(_settings.Ui.Language);
            StatusText = "Configuration reloaded";
            this.RaisePropertyChanged(nameof(Ui));
            this.RaisePropertyChanged(nameof(ProviderModelOptions));
            this.RaisePropertyChanged(nameof(SelectedProviderModel));
            this.RaisePropertyChanged(nameof(SelectedMode));
            this.RaisePropertyChanged(nameof(SupportsImageInput));
            this.RaisePropertyChanged(nameof(SelectedThinking));
            SettingsReloaded?.Invoke();
            RebuildRecentDocuments();
            RefreshTreeStates();
        }

        /// <summary>把当前树的展开状态写回配置，然后保存。</summary>
        public void SaveSettings()
        {
            _settings.Ui.ExpandedDirs = AllNodes(FileTree)
                .Where(n => n.IsDirectory && n.IsExpanded)
                .Select(n => n.FullPath)
                .ToList();
            // 配置被占用/保存失败不应中断新建/打开任务等 UI 流程
            try { _settings.Save(); }
            catch (Exception ex) { AppLog.Write("Save settings failed: " + ex.Message); }
        }

        /// <summary>状态栏左侧：当前 mission 的工作区路径。</summary>
        private string _missionPathText = "";
        public string MissionPathText
        {
            get => _missionPathText;
            private set => this.RaiseAndSetIfChanged(ref _missionPathText, value, nameof(MissionPathText));
        }

        private string _statusText = "Ready";
        public string StatusText
        {
            get => _statusText;
            private set => this.RaiseAndSetIfChanged(ref _statusText, value, nameof(StatusText));
        }

        /// <summary>后台 agent 事件切回 UI 线程写状态栏。</summary>
        public void SetStatus(string text)
            => Dispatcher.UIThread.Post(() => StatusText = text);

        private long _contextChars;
        // ACP agent 通过 usage_update 上报的真实 token 用量与窗口大小（Zed 同样据此显示）。
        private long _acpUsedTokens;
        private long _acpWindowTokens;

        /// <summary>上下文占用：内置 agent 用字符估算；ACP 用 agent 上报的 used/size。</summary>
        public string ContextText
        {
            get
            {
                static string Fmt(long n) => n >= 1_000_000
                    ? (n / 1_000_000.0).ToString("0.0") + "M"
                    : n >= 1000 ? (n / 1000.0).ToString("0.0") + "k" : n.ToString();
                if (UseAcp)
                    return Fmt(_acpUsedTokens) + "/" + Fmt(_acpWindowTokens);
                return Fmt(_contextChars / 4) + "/" + Fmt(_settings.Llm.ContextWindow);
            }
        }

        /// <summary>重置上下文用量估算并刷新显示（切任务/切后端/切模型时调用）。</summary>
        private void ResetContextEstimate()
        {
            _contextChars = 0;
            _acpUsedTokens = 0;
            _acpWindowTokens = 0;
            this.RaisePropertyChanged(nameof(ContextText));
        }

        public bool HasOpenMission => CurrentMission != null;

        /// <summary>会话区标题：s-0001 ~ s-9999，一个 mission 同时只有一个会话。</summary>
        public string SessionTitle => string.IsNullOrEmpty(_currentSessionId) ? "s-0000" : _currentSessionId;

        private string _missionTitle = "(no mission)";
        public string MissionTitle
        {
            get => _missionTitle;
            private set => this.RaiseAndSetIfChanged(ref _missionTitle, value, nameof(MissionTitle));
        }

        private bool _isRunning;
        public bool IsRunning
        {
            get => _isRunning;
            private set
            {
                this.RaiseAndSetIfChanged(ref _isRunning, value, nameof(IsRunning));
                this.RaisePropertyChanged(nameof(SendStopIcon));
                this.RaisePropertyChanged(nameof(SendStopTip));
            }
        }

        public string SendStopIcon => _isRunning ? "⏹" : "➤";
        public string SendStopTip => _isRunning
            ? UiText.Instance.StopTip
            : UiText.Instance.SendTip;

        private string _lastLogLine = "";
        public string LastLogLine
        {
            get => _lastLogLine;
            private set => this.RaiseAndSetIfChanged(ref _lastLogLine, value, nameof(LastLogLine));
        }

        public ObservableCollection<FileTreeNode> FileTree { get; } = new();
        public AgentLogViewModel AgentLog { get; }

        // ============ 内联交互（审批 / 提问），显示在输入框上方，不弹模态框 ============
        private string _interactionText = "";
        public string InteractionText
        {
            get => _interactionText;
            private set => this.RaiseAndSetIfChanged(ref _interactionText, value, nameof(InteractionText));
        }

        public ObservableCollection<string> InteractionChoices { get; } = new();

        private bool _isApproval;
        public bool IsApproval
        {
            get => _isApproval;
            private set => this.RaiseAndSetIfChanged(ref _isApproval, value, nameof(IsApproval));
        }

        private bool _isQuestion;
        public bool IsQuestion
        {
            get => _isQuestion;
            private set => this.RaiseAndSetIfChanged(ref _isQuestion, value, nameof(IsQuestion));
        }

        public bool HasPendingInteraction => _pendingApproval != null || _pendingQuestion != null;

        private DocumentViewModel? _currentDocument;
        /// <summary>当前唯一打开的文档；切换文档会丢弃上一个文档的未保存更改。</summary>
        public DocumentViewModel? CurrentDocument
        {
            get => _currentDocument;
            private set
            {
                if (ReferenceEquals(_currentDocument, value)) return;
                this.RaiseAndSetIfChanged(ref _currentDocument, value, nameof(CurrentDocument));
                this.RaisePropertyChanged(nameof(CurrentTitle));
                this.RaisePropertyChanged(nameof(IsEditMode));
                this.RaisePropertyChanged(nameof(CanEditDocument));
                this.RaisePropertyChanged(nameof(HasCurrentDocument));
                RefreshTreeStates();
            }
        }

        public string CurrentTitle => _currentDocument?.Title ?? "";
        public bool HasCurrentDocument => _currentDocument != null;

        /// <summary>
        /// 编辑开关绑定到 VM 顶层布尔值，避免 CurrentDocument 为 null 时
        /// CurrentDocument.IsEditMode 这种嵌套 TwoWay 绑定的写回链失效。
        /// </summary>
        /// <summary>当前文档是否允许编辑（无文档 / 图片 / 只读文件为 false）。</summary>
        public bool CanEditDocument => _currentDocument?.CanEdit ?? false;

        public bool IsEditMode
        {
            get => _currentDocument?.IsEditMode ?? false;
            set
            {
                if (_currentDocument == null || !_currentDocument.CanEdit ||
                    _currentDocument.IsEditMode == value) return;
                _currentDocument.IsEditMode = value;
                this.RaisePropertyChanged(nameof(IsEditMode));
            }
        }

        public ObservableCollection<DocumentHistoryItem> RecentDocuments { get; } = new();

        /// <summary>输入框待发送的图片（仅当前模型支持视觉输入时可用）。</summary>
        public ObservableCollection<PendingImage> PendingImages { get; } = new();
        public bool HasPendingImages => PendingImages.Count > 0;
        public bool SupportsImageInput => _settings.Llm.SupportsImageInput;
        /// <summary>ACP 后端能否接受图片（由 agent initialize 时声明的 promptCapabilities.image 决定）。</summary>
        public bool AcpCanAcceptImages => _acpClient?.CanAcceptImages ?? false;

        /// <summary>从本地文件附加图片（选图）。</summary>
        public void AttachImageFromFile(string path)
        {
            if (!SupportsImageInput) return;
            if (UseAcp && !AcpCanAcceptImages)
            { StatusText = CoreText.T("ui.acpNoImage"); return; }
            try
            {
                var bytes = File.ReadAllBytes(path);
                if (bytes.Length > LlmConfig.MaxImageBytes) { StatusText = "Image is too large (max 20 MB)"; return; }
                var media = Path.GetExtension(path).ToLowerInvariant() switch
                {
                    ".png" => "image/png", ".jpg" or ".jpeg" => "image/jpeg",
                    ".gif" => "image/gif", ".webp" => "image/webp", _ => ""
                };
                if (string.IsNullOrEmpty(media) || !LlmConfig.ImageMediaTypes.Contains(media))
                { StatusText = "Unsupported image format"; return; }
                PendingImages.Add(new PendingImage(bytes, media, Path.GetFileName(path)));
                this.RaisePropertyChanged(nameof(HasPendingImages));
            }
            catch (Exception ex) { StatusText = "Cannot attach image: " + ex.Message; }
        }

        /// <summary>从剪贴板/拖放附加图片（粘贴）。</summary>
        public void AttachImageBytes(byte[] bytes, string media)
        {
            if (!SupportsImageInput) return;
            if (UseAcp && !AcpCanAcceptImages)
            { StatusText = CoreText.T("ui.acpNoImage"); return; }
            if (bytes.Length > LlmConfig.MaxImageBytes) { StatusText = "Image is too large (max 20 MB)"; return; }
            if (string.IsNullOrEmpty(media) || !LlmConfig.ImageMediaTypes.Contains(media))
            { StatusText = "Unsupported image format"; return; }
            try
            {
                PendingImages.Add(new PendingImage(bytes, media, "pasted"));
                this.RaisePropertyChanged(nameof(HasPendingImages));
            }
            catch (Exception ex) { StatusText = "Cannot attach image: " + ex.Message; }
        }

        public void RemovePendingImage(PendingImage image)
        {
            PendingImages.Remove(image);
            this.RaisePropertyChanged(nameof(HasPendingImages));
        }
        public ObservableCollection<SessionSnapshot> SessionSnapshots { get; } = new();
        public ObservableCollection<Core.Agent.ArchivedSession> ArchivedSessions { get; } = new();
        public ObservableCollection<BackgroundJobView> BackgroundJobs { get; } = new();
        public bool HasBackgroundJobs => BackgroundJobs.Count > 0;

        private void OnJobTick(object? sender, EventArgs e)
        {
            var changed = false;
            foreach (var item in BackgroundJobs.ToList())
            {
                if (!item.Job.IsRunning && item.Job.FinishedAtUtc != null &&
                    DateTime.UtcNow - item.Job.FinishedAtUtc.Value > TimeSpan.FromSeconds(10))
                {
                    // 执行完 10 秒后从提示行移除；输出已写进会话日志和 shell-output 文件。
                    if (_tailJobId == item.Job.Id) ClearBackgroundTail();
                    _agent?.RemoveBackground(item.Job.Id);
                    BackgroundJobs.Remove(item);
                    changed = true;
                    continue;
                }
                item.Refresh();
            }
            // 展开的输出随后台写入持续刷新（每秒一次），否则只显示展开瞬间的内容。
            if (_tailJobId != null && !_tailRefreshing)
                FireAndForget(RefreshBackgroundTailAsync, "refresh background tail");

            if (BackgroundJobs.Count == 0) _jobTimer.IsEnabled = false;
            if (changed) this.RaisePropertyChanged(nameof(HasBackgroundJobs));
        }

        private async Task RefreshBackgroundTailAsync()
        {
            var id = _tailJobId;
            if (id == null) return;
            var job = _agent?.BackgroundJobs.FirstOrDefault(x => x.Id == id);
            if (job == null) return;
            _tailRefreshing = true;
            try
            {
                // 不 ConfigureAwait(false)：留在 UI 线程，避免跨线程触发绑定变更。
                var text = await Core.Agent.MissionTools.ReadTailAsync(job.OutputPath);
                if (_tailJobId == id) BackgroundTail = text;
            }
            finally { _tailRefreshing = false; }
        }

        public void RefreshBackgroundJobs()
        {
            var jobs = _agent?.BackgroundJobs ?? Array.Empty<BackgroundShellJob>();
            var ids = new HashSet<string>(jobs.Select(j => j.Id));
            foreach (var old in BackgroundJobs.ToList())
                if (!ids.Contains(old.Job.Id)) BackgroundJobs.Remove(old);
            foreach (var job in jobs)
                if (!BackgroundJobs.Any(x => x.Job.Id == job.Id))
                    BackgroundJobs.Add(new BackgroundJobView(job));
            _jobTimer.IsEnabled = BackgroundJobs.Count > 0;
            this.RaisePropertyChanged(nameof(HasBackgroundJobs));
        }

        private string? _tailJobId;
        private bool _tailRefreshing;

        private string _backgroundTail = "";
        public string BackgroundTail
        {
            get => _backgroundTail;
            private set
            {
                this.RaiseAndSetIfChanged(ref _backgroundTail, value, nameof(BackgroundTail));
                this.RaisePropertyChanged(nameof(HasBackgroundTail));
                BackgroundTailUpdated?.Invoke();
            }
        }

        /// <summary>后台输出内容更新后通知 UI 滚到底部。</summary>
        public event Action? BackgroundTailUpdated;

        public bool HasBackgroundTail => !string.IsNullOrEmpty(_backgroundTail);

        public async Task ToggleBackgroundTailAsync(BackgroundJobView view)
        {
            // 收起其他已展开项，保证同时只显示一份输出。
            foreach (var other in BackgroundJobs)
                if (other != view) other.SetTailExpanded(false);

            if (view.IsTailExpanded)
            {
                view.SetTailExpanded(false);
                _tailJobId = null;
                BackgroundTail = "";
                return;
            }

            var job = _agent?.BackgroundJobs.FirstOrDefault(x => x.Id == view.Job.Id);
            if (job == null) return;
            _tailJobId = view.Job.Id;
            view.SetTailExpanded(true);
            BackgroundTail = await Core.Agent.MissionTools.ReadTailAsync(job.OutputPath);
        }

        public void ClearBackgroundTail()
        {
            _tailJobId = null;
            BackgroundTail = "";
        }

        /// <summary>后端下拉框选中变化后：关闭旧会话，按新后端刷新列表（选中 ACP 才启动会话）。</summary>
        private void OnBackendChanged()
        {
            CloseAcp();
            StatusText = UseAcp ? "Agent backend: " + _settings.AgentBackend + " (connecting...)"
                                : "Agent backend: Builtin";
            ResetContextEstimate();
            Core.State.AppLog.Write("agent backend selected: " + _settings.AgentBackend);
            if (UseAcp)
            {
                // 选中 ACP server 后启动会话，由 EnsureAcpAsync 拉到选项后刷新 Provider/Model 列表。
                if (_currentMission != null)
                    FireAndForget(async () => await EnsureAcpAsync(CancellationToken.None), "init ACP on select");
            }
            else
            {
                // 回到内置：列表一直有效，立即刷新。
                this.RaisePropertyChanged(nameof(ProviderModelOptions));
                this.RaisePropertyChanged(nameof(SelectedProviderModel));
            }
        }

        /// <summary>切换浅色/深色主题并持久化。</summary>
        public void ToggleTheme()
        {
            var light = !string.Equals(_settings.Ui.Theme, "Light", StringComparison.OrdinalIgnoreCase);
            _settings.Ui.Theme = light ? "Light" : "Dark";
            SaveSettings();
            SpecMission.UI.App.ApplyTheme(_settings.Ui.Theme);
            StatusText = light ? "Theme: Light" : "Theme: Dark";
        }

        /// <summary>手动压缩上下文。useModel=false 仅用规则；true 允许模型摘要兜底。</summary>
        public async Task CompactNowAsync(bool useModel)
        {
            if (_currentMission == null || IsRunning) return;
            EnsureAgentCreated();
            var agent = _agent;
            if (agent == null) return;
            StatusText = "Compacting...";
            var mode = useModel ? CompactionMode.Model : CompactionMode.Deterministic;
            var result = await agent.CompactAsync(mode);
            // 压缩后日志估算值重置为压缩后字符数（4 字符≈1 token），否则显示仍停留在旧值。
            if (result.Compacted)
            {
                _contextChars = result.AfterChars;
                this.RaisePropertyChanged(nameof(ContextText));
                RefreshSessionSnapshots();
            }
            StatusText = result.Message;
            Core.State.AppLog.Write("manual compaction: " + result.Message);
        }

        // ============ 中断恢复（手动） ============

        private string? _recoveryClaim;
        public string? RecoveryClaim
        {
            get => _recoveryClaim;
            private set
            {
                this.RaiseAndSetIfChanged(ref _recoveryClaim, value, nameof(RecoveryClaim));
                this.RaisePropertyChanged(nameof(HasRecoverableClaim));
            }
        }
        public bool HasRecoverableClaim => !string.IsNullOrEmpty(_recoveryClaim);

        /// <summary>打开任务时检测上次异常退出遗留的执行 claim，提示用户手动恢复。</summary>
        public void RefreshRecovery()
        {
            RecoveryClaim = _currentMission == null ? null
                : SpecAgent.ReadClaim(_currentMission.StateFile);
            if (HasRecoverableClaim)
                StatusText = CoreText.T("ui.recoveryHint");
        }

        /// <summary>用户选择不恢复：清除 claim。</summary>
        public void DismissRecovery()
        {
            if (_currentMission == null) return;
            SpecAgent.ClearClaimInFile(_currentMission.StateFile);
            RecoveryClaim = null;
            StatusText = "Recovery dismissed";
            Core.State.AppLog.Write("recovery dismissed");
        }

        /// <summary>从最新快照恢复上次中断的会话（不自动续跑，恢复后由用户继续发指令）。</summary>
        public async Task ResumeInterruptedAsync()
        {
            if (_currentMission == null || IsRunning || _recoveryClaim == null) return;
            EnsureAgentCreated();
            var agent = _agent;
            if (agent == null) return;

            var snapshots = SpecAgent.ListSnapshots(_currentMission.SessionsDir);
            if (snapshots.Count > 0)
                await agent.RestoreSnapshotAsync(snapshots[0].FilePath);
            RecoveryClaim = null;
            StatusText = CoreText.T("ui.restoreDone");
            AgentLog.Append(new AgentEvent
            {
                Type = AgentEventType.Thought,
                Text = CoreText.T("ui.restoreDoneEvent")
            });
            RefreshSessionSnapshots();
        }

        public void StopBackground(string id)
        {
            _agent?.StopBackground(id);
            Core.State.AppLog.Write("background stop requested: " + id);
            RefreshBackgroundJobs();
            StatusText = CoreText.T("ui.stopRequested");
        }

        private DocumentHistoryItem? _selectedHistory;
        private bool _ignoreHistorySelection;
        public DocumentHistoryItem? SelectedHistory
        {
            get => _selectedHistory;
            set
            {
                if (ReferenceEquals(_selectedHistory, value)) return;
                this.RaiseAndSetIfChanged(ref _selectedHistory, value, nameof(SelectedHistory));
                if (!_ignoreHistorySelection && value != null) OpenDocumentFromHistory(value);
            }
        }

        // ============ 命令 ============
        public IReactiveCommand<Unit, Unit> CreateNewCommand { get; }
        public IReactiveCommand<Unit, Unit> OpenHistoryCommand { get; }
        public IReactiveCommand<string, Unit> SendNoteCommand { get; }
        public IReactiveCommand<Unit, Unit> CloseMissionCommand { get; }
        public IReactiveCommand<Core.State.QuickAction, Unit> QuickActionCommand { get; }
        public IReactiveCommand<SessionSnapshot, Unit> RollbackCommand { get; }
        public IReactiveCommand<Unit, Unit> NewSessionCommand { get; }
        public IReactiveCommand<Core.Agent.ArchivedSession, Unit> SwitchSessionCommand { get; }
        public IReactiveCommand<Unit, Unit> StopCommand { get; }

        /// <summary>定时批量刷新日志：避免流式事件逐条 Post 阻塞 UI 队列。</summary>
        private void FlushLogEvents(object? sender, EventArgs e)
        {
            var flushed = 0;
            while (flushed < 200 && _pendingEvents.TryDequeue(out var ev))
            {
                AgentLog.Append(ev);
                _contextChars += (ev.Text?.Length ?? 0) + (ev.Args?.Length ?? 0);
                flushed++;
                var loop = _loopGuard.Observe(ev);
                if (loop != null)
                    FireAndForget(() => HandleLoopDetectedAsync(loop), "loop guard");
            }
            if (flushed > 0)
            {
                this.RaisePropertyChanged(nameof(ContextText));
                LogFlushed?.Invoke();
            }
        }

        // ============ 文件监控 / 外部变更 ============

        private bool IsSuppressed(string path)
        {
            lock (_suppressLock)
                return _suppressUntil.TryGetValue(path, out var until) && DateTime.UtcNow < until;
        }

        private static bool PathsEqual(string? a, string? b)
            => !string.IsNullOrEmpty(a) && !string.IsNullOrEmpty(b)
               && string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

        private void OnWorkspaceChanged(object? sender, EventArgs e)
        {
            // 重命名进行中不能重建树：会销毁内联输入框，LostFocus 被当成改名确认。
            if (_renamingNode != null)
            {
                while (_changedPaths.TryDequeue(out _)) { }
                return;
            }
            _watchTimer.Stop();
            RefreshFileTree();

            var changed = new List<string>();
            while (_changedPaths.TryDequeue(out var p)) changed.Add(p);
            var doc = CurrentDocument;
            if (doc == null || changed.Count == 0) return;
            if (!changed.Any(p => PathsEqual(p, doc.FilePath))) return;
            if (IsSuppressed(doc.FilePath)) return;

            if (doc.IsEditMode)
            {
                // 编辑中不覆盖本地内容，标记冲突（目录树红色）。
                doc.HasExternalConflict = true;
                SetStatus("External change - conflict");
            }
            else
            {
                doc.Reload();
                SetStatus("File reloaded (external change)");
            }
            RefreshTreeStates();
        }

        // UNC/WSL 下 FileSystemWatcher 的创建/写入事件不可靠，1s 轮询兜底。
        private static readonly HashSet<string> PollIgnored = new(StringComparer.OrdinalIgnoreCase)
        {
            ".git", ".svn", ".hg", ".vs", ".idea", "node_modules", "bin", "obj"
        };

        private void OnPollTick(object? sender, EventArgs e)
        {
            if (_currentMission == null) return;
            if (!Directory.Exists(_currentMission.Dir)) return;
            if (_renamingNode != null) return; // 重命名中暂停轮询，避免重建树让输入框失焦

            // 1) 文件树：对比路径集合（含目录），变化则重建。
            var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                foreach (var dir in Directory.EnumerateDirectories(_currentMission.Dir, "*", SearchOption.AllDirectories))
                    if (!IsIgnoredPath(dir)) paths.Add(dir);
                foreach (var file in Directory.EnumerateFiles(_currentMission.Dir, "*", SearchOption.AllDirectories))
                    if (!IsIgnoredPath(file)) paths.Add(file);
            }
            catch { return; }
            if (!paths.SetEquals(_treeSnapshot))
            {
                _treeSnapshot.Clear();
                foreach (var p in paths) _treeSnapshot.Add(p);
                RefreshFileTree();
            }

            // 2) 当前文档：对比修改时间与大小，变化则按外部变更处理。
            var doc = CurrentDocument;
            if (doc == null) return;
            var stamp = StampOf(doc.FilePath);
            if (IsSuppressed(doc.FilePath)) { _docStamp = stamp; return; } // 自身保存，更新基准避免误判
            if (_docStamp == null) { _docStamp = stamp; return; }
            if (stamp == _docStamp) return;

            _docStamp = stamp;
            if (doc.IsEditMode)
            {
                doc.HasExternalConflict = true;
                SetStatus("External change - conflict");
            }
            else
            {
                doc.Reload();
                SetStatus("File reloaded (external change)");
            }
            RefreshTreeStates();
        }

        private static bool IsIgnoredPath(string path)
            => path.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                   .Any(part => PollIgnored.Contains(part));

        private static (DateTime Utc, long Length) StampOf(string path)
        {
            try
            {
                var info = new FileInfo(path);
                return (info.LastWriteTimeUtc, info.Length);
            }
            catch { return (DateTime.MinValue, -1); }
        }

        private void WatchWorkspace(MissionPaths paths)
        {
            _watcher?.Dispose();
            _watcher = null;
            _watchTimer.Stop();
            _pollTimer.Stop();
            _treeSnapshot.Clear();
            _docStamp = null;
            if (!Directory.Exists(paths.Dir)) return;
            // 初始化快照，避免第一次轮询把整个目录当作"新增"而重建一次。
            try
            {
                foreach (var d in Directory.EnumerateDirectories(paths.Dir, "*", SearchOption.AllDirectories))
                    if (!IsIgnoredPath(d)) _treeSnapshot.Add(d);
                foreach (var f in Directory.EnumerateFiles(paths.Dir, "*", SearchOption.AllDirectories))
                    if (!IsIgnoredPath(f)) _treeSnapshot.Add(f);
            }
            catch { }
            _pollTimer.Start();
            _watcher = new FileSystemWatcher(paths.Dir)
            {
                IncludeSubdirectories = true,
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite
            };
            _watcher.Created += OnFileChanged;
            _watcher.Deleted += OnFileChanged;
            _watcher.Renamed += OnFileChanged;
            _watcher.Changed += OnFileChanged;
            _watcher.EnableRaisingEvents = true;
        }

        private void OnFileChanged(object sender, FileSystemEventArgs e)
        {
            // 自身保存触发的变更不视为外部冲突。
            if (IsSuppressed(e.FullPath)) return;
            _changedPaths.Enqueue(e.FullPath);
            // 防抖：连续变化只在最后一次 300ms 后处理一次。
            Dispatcher.UIThread.Post(() =>
            {
                _watchTimer.Stop();
                _watchTimer.Start();
            });
        }

        private void ResetAgent()
        {
            _agent?.Dispose();
            _agent = null;
        }

        private void CancelRunning()
        {
            if (_cts == null) return;
            _cts.Cancel();
            _cts.Dispose();
            _cts = null;
        }

        public void Dispose()
        {
            Core.State.AppSettings.ConfigChanged -= OnConfigChanged;
            SpecMission.UI.App.ThemeChanged -= OnThemeChanged;
            _watcher?.Dispose();
            _watcher = null;
            CancelRunning();
            CancelPendingInteractions();
            CloseAcp();
            ResetAgent();
            _logTimer.Stop();
            _watchTimer.Stop();
            _pollTimer.Stop();
            _jobTimer.Stop();
        }

        public void Stop()
        {
            if (_acpClient != null && _acpSessionId != null)
                _acpClient.Cancel(_acpSessionId);
            CancelRunning();
            CancelPendingInteractions();
            SetStatus("Stopped");
        }

        /// <summary>
        /// 循环保护触发：中断当前回合（ACP=session/cancel，Builtin=取消令牌），
        /// 再用内联交互询问「继续 / 停止」——不直接终止，避免误报夺走控制权。
        /// </summary>
        private async Task HandleLoopDetectedAsync(string reason)
        {
            if (!IsRunning) return;
            Core.State.AppLog.Write("loop guard triggered: " + reason);
            Stop();
            _pendingEvents.Enqueue(new AgentEvent
            {
                Type = AgentEventType.Error,
                Text = CoreText.T("ui.loopPaused", reason)
            });

            var tcs = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                SettlePreviousInteraction();
                _pendingQuestion = tcs;
                InteractionText = CoreText.T("ui.loopAsk", reason);
                InteractionChoices.Clear();
                InteractionChoices.Add(CoreText.T("ui.continue"));
                InteractionChoices.Add(CoreText.T("ui.stop"));
                IsApproval = false;
                IsQuestion = true;
                this.RaisePropertyChanged(nameof(HasPendingInteraction));
                StatusText = "Loop detected - paused";
            });

            var answer = await tcs.Task.ConfigureAwait(false);
            if (answer == CoreText.T("ui.continue"))
            {
                var input = string.IsNullOrWhiteSpace(_lastRunInput) ? CoreText.T("ui.continueTask") : _lastRunInput;
                await Dispatcher.UIThread.InvokeAsync(() => _ = SendNoteAsync(input));
            }
            else
            {
                await Dispatcher.UIThread.InvokeAsync(() => StatusText = "Loop stopped");
            }
        }

        public void CloseMission()
        {
            _watcher?.Dispose();
            _watcher = null;
            _pollTimer.Stop();
            _treeSnapshot.Clear();
            _docStamp = null;
            CancelRunning();
            CancelPendingInteractions();
            CloseAcp();
            while (_pendingEvents.TryDequeue(out _)) { }

            // 关闭全部区域：文档、文件树、会话日志都清空。
            if (_currentDocument != null)
            {
                _currentDocument.Saved -= OnDocumentSaved;
                _currentDocument.PropertyChanged -= OnDocumentPropertyChanged;
            }
            CurrentDocument = null;
            SelectedHistory = null;
            FileTree.Clear();
            SessionSnapshots.Clear();
            ArchivedSessions.Clear();
            BackgroundJobs.Clear();
            BackgroundTail = "";
            MissionPathText = "";
            _jobTimer.IsEnabled = false;
            PendingMessages.Clear();
            while (_steerQueue.TryDequeue(out _)) { }
            this.RaisePropertyChanged(nameof(HasPendingMessages));
            this.RaisePropertyChanged(nameof(HasBackgroundJobs));
            AgentLog.Clear();
            CurrentMission = null;
            MissionTitle = "(no mission)";
            _currentSessionId = "";
            this.RaisePropertyChanged(nameof(SessionTitle));
            ResetContextEstimate();
            ResetAgent();
            StatusText = "Closed";
        }

        /// <summary>快捷按钮即预置提示词：一律当作用户消息发送给 AI。</summary>
        private async Task RunQuickActionAsync(Core.State.QuickAction action)
            => await SendNoteAsync(string.IsNullOrWhiteSpace(action.Prompt) ? action.Label : action.Prompt);

        // ============ 消息队列（运行中先入队，队列项可选立即发出） ============

        public ObservableCollection<PendingMessage> PendingMessages { get; } = new();
        public bool HasPendingMessages => PendingMessages.Count > 0;

        private bool _drainingQueue;

        // ============ 队列消息持久化 ============

        private void SaveInbox()
        {
            if (_currentMission == null) return;
            Core.Mission.MissionInbox.Save(_currentMission.InboxFile,
                PendingMessages.Select(m => new Core.Mission.QueuedMessage
                {
                    Text = m.Text, IsSteer = m.IsSteer, QueuedAtUtc = m.QueuedAtUtc
                }));
        }

        /// <summary>打开任务时恢复排队消息（只恢复显示，不自动发送——上下文可能已变）。</summary>
        private void LoadInbox()
        {
            PendingMessages.Clear();
            if (_currentMission != null)
            {
                foreach (var q in Core.Mission.MissionInbox.Load(_currentMission.InboxFile))
                    PendingMessages.Add(new PendingMessage(q.Text, q.IsSteer, q.QueuedAtUtc));
            }
            this.RaisePropertyChanged(nameof(HasPendingMessages));
            if (PendingMessages.Count > 0)
                StatusText = CoreText.T("ui.restoredQueued", PendingMessages.Count);
        }

        private void AddPending(string text, bool steer)
        {
            PendingMessages.Add(new PendingMessage(text, steer));
            this.RaisePropertyChanged(nameof(HasPendingMessages));
            SaveInbox();
            Core.State.AppLog.Write($"message queued steer={steer} text={text}");
            StatusText = steer ? CoreText.T("ui.queuedPriority") : CoreText.T("ui.queued");
        }

        private void RemovePending(PendingMessage item)
        {
            PendingMessages.Remove(item);
            this.RaisePropertyChanged(nameof(HasPendingMessages));
            SaveInbox();
        }

        /// <summary>Ctrl+Enter：运行中则作为 steer 入队，空闲则直接发送。</summary>
        public async Task SendSteerAsync(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return;
            if (IsRunning)
            {
                AddPending(text, steer: true);
                _steerQueue.Enqueue(text);
                return;
            }
            await SendNoteAsync(text);
        }

        private string? TakeSteerMessage()
        {
            if (!_steerQueue.TryDequeue(out var text)) return null;
            var item = PendingMessages.FirstOrDefault(x => x.IsSteer && x.Text == text);
            if (item != null) RemovePending(item);
            return text;
        }

        /// <summary>队列项「立即发出」：标为 steer，agent 在当前轮安全点注入，不取消当前轮。</summary>
        public void SendQueuedNow(PendingMessage item)
        {
            if (!PendingMessages.Contains(item)) return;
            item.IsSteer = true;
            _steerQueue.Enqueue(item.Text);
            SaveInbox();
            Core.State.AppLog.Write("queued message marked steer: " + item.Text);
            StatusText = CoreText.T("ui.sendNowMarked");
        }

        public void CancelQueued(PendingMessage item)
        {
            RemovePending(item);
            StatusText = CoreText.T("ui.queuedCancelled");
        }

        private async Task DrainQueueAsync()
        {
            if (_drainingQueue) return;
            _drainingQueue = true;
            // 未被当前轮消费的 steer 由 drain 统一发送，避免与新的一轮重复。
            while (_steerQueue.TryDequeue(out _)) { }
            try
            {
                while (PendingMessages.Count > 0 && !IsRunning)
                {
                    var item = PendingMessages.First();
                    RemovePending(item);
                    await SendNoteCoreAsync(item.Text, item.IsSteer);
                }
            }
            finally { _drainingQueue = false; }
        }

        /// <summary>用户发送：运行中先入队，空闲直接跑。</summary>
        private async Task SendNoteAsync(string text)
        {
            if (string.IsNullOrWhiteSpace(text) && PendingImages.Count == 0) return;
            if (IsRunning || _currentMission == null)
            {
                if (PendingImages.Count > 0) { StatusText = "Cannot attach images while running"; return; }
                AddPending(text, steer: false); return;
            }
            await SendNoteCoreAsync(text, steer: false);
        }

        /// <summary>实际执行一轮 note。</summary>
        private async Task SendNoteCoreAsync(string text, bool steer)
        {
            if (string.IsNullOrWhiteSpace(text) && PendingImages.Count == 0) return;
            if (_currentMission == null) return;
            var imageArgs = PendingImages.Count > 0
                ? PendingImages.Select(x => (x.Data, x.MediaType)).ToList()
                : null;
            PendingImages.Clear();
            this.RaisePropertyChanged(nameof(HasPendingImages));
            _lastRunInput = text;
            _loopGuard.Reset();
            _pendingEvents.Enqueue(new AgentEvent { Type = AgentEventType.Thought, Text = "You: " + text });
            EnsureAgentCreated();
            var agent = _agent;
            if (agent == null) return;

            IsRunning = true;
            StatusText = steer ? "Sending (steer)..." : "Sending note...";
            CancelRunning();
            _cts = new CancellationTokenSource();
            try
            {
                if (UseAcp)
                    await SendAcpNoteAsync(text, imageArgs);
                else
                    await Task.Run(() => agent.SendNoteAsync(text, _cts!.Token, imageArgs));
            }
            catch (Exception ex)
            {
                _pendingEvents.Enqueue(new AgentEvent { Type = AgentEventType.Error, Text = ex.Message });
            }
            finally
            {
                IsRunning = false;
                StatusText = "Ready";
                RefreshSessionSnapshots();
                RefreshBackgroundJobs();
                await DrainQueueAsync();
            }
        }

        // ============ ACP 后端（外部 agent，如 opencode） ============

        private bool UseAcp => !string.Equals(_settings.AgentBackend, "Builtin", StringComparison.OrdinalIgnoreCase);

        /// <summary>后端下拉框选项：Builtin + 配置的 ACP server name。</summary>
        public IList<string> BackendNames
        {
            get
            {
                var list = new List<string> { "Builtin" };
                list.AddRange(_settings.AcpServers.Select(s => s.Name));
                return list;
            }
        }

        public string SelectedBackend
        {
            get => _settings.AgentBackend;
            set
            {
                if (string.IsNullOrWhiteSpace(value) || _settings.AgentBackend == value) return;
                _settings.AgentBackend = value;
                SaveSettings();
                OnBackendChanged();
            }
        }

        /// <summary>当前选中的 ACP server 配置（Builtin 时为 null）。</summary>
        private AcpServerConfig? CurrentAcpServer => UseAcp
            ? _settings.AcpServers.FirstOrDefault(s => s.Name == _settings.AgentBackend)
            : null;

        /// <summary>确保 ACP 客户端已启动并创建了会话。</summary>
        private async Task<AcpClient?> EnsureAcpAsync(CancellationToken ct)
        {
            if (_currentMission == null) return null;
            if (_acpClient != null && _acpSessionId != null) return _acpClient;
            var server = CurrentAcpServer;
            if (server == null) return null;
            CloseAcp();
            var command = string.Join(" ", new[] { server.Command, server.Args }
                .Where(s => !string.IsNullOrWhiteSpace(s)));
            var client = new AcpClient(command, _currentMission.Dir, this);
            client.OnUpdate += OnAcpUpdate;
            client.OnDisconnected += msg => Dispatcher.UIThread.Post(() =>
            {
                StatusText = "ACP agent disconnected: " + msg;
                CloseAcp();
            });
            try
            {
                await client.StartAsync("SpecMission", "0.1.0", ct);
                var session = await client.NewSessionAsync(_currentMission.Dir, ct);
                _acpSessionId = session.SessionId;
                // 用 agent 返回的 model option 填充下拉框。
                var modelOpt = session.ConfigOptions.FirstOrDefault(o => o.Id == "model");
                if (modelOpt != null)
                {
                    _acpModelOptions = modelOpt.Options.ToList();
                    var fallback = string.IsNullOrEmpty(modelOpt.CurrentValue)
                        ? (_acpModelOptions.FirstOrDefault()?.Value ?? "")
                        : modelOpt.CurrentValue;
                    // 该 server 配置的首选模型若存在于 agent 选项中则使用，否则回退到 agent 默认值，并更新配置。
                    var configured = server.Model;
                    _acpSelectedModel = !string.IsNullOrEmpty(configured) &&
                                        _acpModelOptions.Any(o => string.Equals(o.Value, configured, StringComparison.OrdinalIgnoreCase))
                        ? configured : fallback;
                    if (!string.Equals(configured, _acpSelectedModel, StringComparison.OrdinalIgnoreCase))
                    {
                        server.Model = _acpSelectedModel;
                        SaveSettings();
                    }
                    if (!string.IsNullOrEmpty(_acpSelectedModel))
                        await client.SetConfigOptionAsync(session.SessionId, "model", _acpSelectedModel, ct);
                }
                _acpClient = client;
                // 两批通知：先刷新 ItemsSource，再设 SelectedItem，避免 ComboBox 在空列表时写入旧值。
                await Dispatcher.UIThread.InvokeAsync(() =>
                {
                    this.RaisePropertyChanged(nameof(ProviderModelOptions));
                });
                await Dispatcher.UIThread.InvokeAsync(() =>
                {
                    this.RaisePropertyChanged(nameof(SelectedProviderModel));
                }, DispatcherPriority.Render);
                Core.State.AppLog.Write("ACP session started: " + _acpSessionId + " model=" + _acpSelectedModel);
                return client;
            }
            catch (Exception ex)
            {
                Core.State.AppLog.Write("ACP start failed: " + ex.Message);
                client.Dispose();
                _pendingEvents.Enqueue(new AgentEvent { Type = AgentEventType.Error, Text = CoreText.T("ui.acpStartFailed", ex.Message) });
                return null;
            }
        }

        private void CloseAcp()
        {
            _acpClient?.Dispose();
            _acpClient = null;
            _acpSessionId = null;
            _acpModelOptions.Clear();
        }

        /// <summary>把 ACP session/update 映射到现有会话日志。</summary>
        private void OnAcpUpdate(SessionUpdate update)
        {
            // ACP 的 usage_update 带真实 used/size（Zed 同样据此显示上下文用量）。
            if (update.Type == "usage_update")
            {
                Dispatcher.UIThread.Post(() =>
                {
                    _acpUsedTokens = update.UsedTokens;
                    if (update.WindowTokens > 0) _acpWindowTokens = update.WindowTokens;
                    this.RaisePropertyChanged(nameof(ContextText));
                });
                return;
            }
            AgentEventType type;
            string text;
            string tool = "";
            string args = "";
            switch (update.Type)
            {
                case "agent_message_chunk": type = AgentEventType.Thought; text = update.Text; break;
                case "agent_thought_chunk": type = AgentEventType.Reasoning; text = update.Text; break;
                case "tool_call":
                    type = AgentEventType.ToolCall;
                    text = update.Update.ValueKind == JsonValueKind.Object && update.Update.TryGetProperty("title", out var t)
                        ? t.ToString() : update.Type;
                    // 带完整参数做循环检测签名；tool_call_update 是同一调用的状态更新，不算新调用。
                    if (update.Update.ValueKind == JsonValueKind.Object)
                    {
                        if (update.Update.TryGetProperty("kind", out var k)) tool = k.ToString();
                        if (update.Update.TryGetProperty("rawInput", out var ri)) args = ri.GetRawText();
                    }
                    break;
                case "tool_call_update":
                    type = AgentEventType.ToolResult;
                    text = update.Type;
                    break;
                default: return;
            }
            if (string.IsNullOrEmpty(text)) return;
            // 同 messageId 的流式 chunk 合并成一条（与内置 agent 的 StreamId 机制一致）。
            var streamId = string.IsNullOrEmpty(update.MessageId) ? "" : "acp-" + update.MessageId;
            _pendingEvents.Enqueue(new AgentEvent { Type = type, Text = text, Tool = tool, Args = args, StreamId = streamId });
        }

        // IAcpHost：agent 反向请求的文件读写（限制在任务目录）与权限审批。

        /// <summary>把相对路径解析到任务目录内，并严格校验不逃逸（避免 StartsWith 的兄弟目录前缀绕过）。</summary>
        private string? ResolveInMission(string path)
        {
            if (_currentMission == null || string.IsNullOrWhiteSpace(path)) return null;
            try
            {
                var full = Path.GetFullPath(Path.Combine(_currentMission.Dir, path));
                var rel = Path.GetRelativePath(_currentMission.Dir, full);
                if (Path.IsPathRooted(rel) || rel == ".." ||
                    rel.StartsWith(".." + Path.DirectorySeparatorChar) ||
                    rel.StartsWith(".." + Path.AltDirectorySeparatorChar))
                    return null;
                return full;
            }
            catch { return null; }
        }

        public string? ReadText(string path, int? line, int? limit)
        {
            var full = ResolveInMission(path);
            if (full == null) return null;
            try
            {
                if (!File.Exists(full)) return null;
                if (!File.Exists(full)) return null;
                var text = File.ReadAllText(full);
                if (line.HasValue)
                {
                    var lines = text.Split('\n');
                    var start = Math.Clamp(line.Value - 1, 0, lines.Length - 1);
                    var count = Math.Clamp(limit ?? 100, 1, 1000);
                    text = string.Join("\n", lines.Skip(start).Take(count));
                }
                return text;
            }
            catch { return null; }
        }

        public bool WriteText(string path, string content)
        {
            var full = ResolveInMission(path);
            if (full == null) return false;
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(full)!);
                File.WriteAllText(full, content, new System.Text.UTF8Encoding(false));
                return true;
            }
            catch { return false; }
        }

        public async Task<string> RequestPermission(PermissionRequest request, CancellationToken ct)
        {
            var desc = request.ToolCall.Title;
            var req = new ApprovalRequest
            {
                Tool = "acp:" + request.ToolCall.Kind,
                Description = desc,
                Category = PermissionCategory.External,
                Reason = CoreText.T("ui.acpAgentRequest"),
                RuleKey = ""
            };
            var ok = await ConfirmAsync(req);
            if (!ok) return "";
            // 优先 allow_once，其次任意 allow_* 选项。
            var opt = request.Options.FirstOrDefault(o => o.Kind == "allow_once")
                      ?? request.Options.FirstOrDefault(o => o.Kind.StartsWith("allow", StringComparison.OrdinalIgnoreCase));
            return opt?.OptionId ?? "";
        }

        /// <summary>经 ACP 后端发送一轮 note。</summary>
        private async Task SendAcpNoteAsync(string text,
            IReadOnlyList<(byte[] Data, string MediaType)>? images = null)
        {
            var client = await EnsureAcpAsync(_cts!.Token);
            if (client == null || _acpSessionId == null) return;
            await client.PromptAsync(_acpSessionId, text, images, _cts!.Token);
        }

        // ============ 业务方法 ============

        /// <summary>新建任务：选择本地文件夹作为任务根目录；无窗口或未选择则取消。</summary>
        private async Task CreateNewAsync()
        {
            var window = (Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.MainWindow;
            string? folder = null;

            if (window != null)
            {
                folder = await Dispatcher.UIThread.InvokeAsync(async () =>
                {
                    var result = await window.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
                    {
                        Title = UiText.Instance.SelectFolder,
                        AllowMultiple = false
                    });
                    return result.Count > 0 ? result[0].TryGetLocalPath() : null;
                });
            }
            if (string.IsNullOrWhiteSpace(folder)) return; // 未选择文件夹（含无窗口）则取消

            // 一个工作目录只对应一个 mission：已存在则复用其 id（会话/归档/队列不割裂），否则新建。
            var existing = _missions.FindByRoot(folder);
            var isExisting = existing != null;
            var paths = existing ?? _missions.Create("", folder);
            RememberRoot(paths.Dir);
            SetMission(paths);
            StatusText = isExisting ? CoreText.T("ui.openedExisting") : "Created: " + paths.Id;
            // 不默认打开 spec.md：由用户从文件树选择要查看/编辑的文件。
        }

        /// <summary>命令行按 id 打开任务（供调试/自动化直接指定工作区）。</summary>
        public void OpenMissionById(string id)
        {
            var paths = _missions.GetPaths(id);
            RememberRoot(paths.Dir);
            SetMission(paths);
        }

        private void RememberRoot(string root)
        {
            _settings.Workspace.LastRoot = root;
            _settings.Workspace.RecentRoots.RemoveAll(r => string.Equals(r, root, StringComparison.OrdinalIgnoreCase));
            _settings.Workspace.RecentRoots.Insert(0, root);
            if (_settings.Workspace.RecentRoots.Count > 10)
                _settings.Workspace.RecentRoots.RemoveRange(10, _settings.Workspace.RecentRoots.Count - 10);
            SaveSettings();
        }

        public void SetMission(MissionPaths paths)
        {
            CloseAcp(); // 旧任务的 ACP 会话属于旧工作区，切任务先关闭
            // 重新打开任务（含用「打开任务目录」方式复用同一 mission）即恢复其在最近任务列表的可见性
            _missions.SetRecentVisibility(paths.Id, true);
            _currentMission = paths;
            CurrentMission = paths;
            var meta = _missions.LoadMeta(paths.Id);
            // 会话：按 mission 的计数恢复/初始化当前会话 id（一个 mission 同时只有一个会话）。
            var counter = meta?.SessionCounter ?? 0;
            _currentSessionId = !string.IsNullOrEmpty(meta?.CurrentSessionId)
                ? meta!.CurrentSessionId
                : "s-" + (counter > 0 ? counter : 1).ToString("D4");
            if (counter == 0 || string.IsNullOrEmpty(meta?.CurrentSessionId))
            {
                var m = meta ?? new Core.Mission.MissionMeta
                {
                    Id = paths.Id, Name = paths.Id, RootPath = paths.Dir,
                    CreatedAtUtc = DateTime.UtcNow.ToString("o")
                };
                m.SessionCounter = counter > 0 ? counter : 1;
                m.CurrentSessionId = _currentSessionId;
                m.UpdatedAtUtc = DateTime.UtcNow.ToString("o");
                _missions.SaveMeta(paths.Id, m);
            }
            this.RaisePropertyChanged(nameof(SessionTitle));
            // 名称统一用完整 id（meta.Name 也存完整 id），不再显示短 id。
            MissionTitle = paths.Id;
            MissionPathText = paths.Dir;
            StatusText = "Opened: " + MissionTitle;
            ResetContextEstimate();

            // 切换任务关闭上一个任务的文档，避免继续编辑旧工作区文件。
            if (_currentDocument != null)
            {
                _currentDocument.Saved -= OnDocumentSaved;
                _currentDocument.PropertyChanged -= OnDocumentPropertyChanged;
            }
            CurrentDocument = null;
            WatchWorkspace(paths);
            RefreshFileTree();
            RebuildRecentDocuments();
            RefreshSessionSnapshots();
            RefreshArchivedSessions();
            LoadInbox();
            RefreshBackgroundJobs();
            RefreshRecovery();
            if (SessionSnapshots.Count == 0)
            {
                // 首次打开任务先留一份基线快照，之后每轮运行再追加。
                EnsureAgentCreated();
                var agentForSnapshot = _agent;
                if (agentForSnapshot != null)
                    FireAndForget(async () =>
                    {
                        await agentForSnapshot.SaveSnapshotAsync(CoreText.T("ui.snapshotCreated"));
                        await Dispatcher.UIThread.InvokeAsync(RefreshSessionSnapshots);
                    }, "baseline snapshot");
            }
            // 若当前后端是 ACP，打开工作区后立即连接一次，刷新 Provider/Model 列表
            // （否则默认下拉只显示 server 名，Provider 为空，需手动切换才填充）。
            if (UseAcp)
                FireAndForget(async () => await EnsureAcpAsync(CancellationToken.None), "init ACP on open");
        }

        // ============ 单文档与历史 ============

        private static bool IsImage(string path)
            => Path.GetExtension(path).ToLowerInvariant() is ".png" or ".jpg" or ".jpeg"
                or ".gif" or ".svg" or ".webp" or ".bmp";

        /// <summary>打开（或切换到）一个文档；切换时丢弃上一个文档的未保存更改。</summary>
        public DocumentViewModel OpenDocument(string filePath, bool? isReadonly = null)
        {
            var path = Path.GetFullPath(filePath);
            var previous = _currentDocument;
            var discarded = previous?.IsModified ?? false;
            if (previous != null)
            {
                previous.Saved -= OnDocumentSaved;
                previous.PropertyChanged -= OnDocumentPropertyChanged;
            }

            var doc = new DocumentViewModel(path, Path.GetFileName(path), isReadonly ?? IsImage(path));
            doc.Saved += OnDocumentSaved;
            doc.PropertyChanged += OnDocumentPropertyChanged;
            CurrentDocument = doc;
            _docStamp = StampOf(path); // 轮询基准切换到新文档
            AddToHistory(path);
            ExpandAncestors(path);
            RefreshTreeStates();
            StatusText = discarded
                ? "Switched to " + doc.Title + " (unsaved changes discarded)"
                : "Opened: " + doc.Title;
            return doc;
        }

        public void OpenFromTree(string filePath) => OpenDocument(filePath);

        private void OnDocumentSaved()
        {
            var doc = _currentDocument;
            if (doc != null)
            {
                lock (_suppressLock)
                    _suppressUntil[doc.FilePath] = DateTime.UtcNow.AddSeconds(1);
            }
            StatusText = doc != null && doc.IsOversized
                ? CoreText.T("ui.savedOversized")
                : "Saved";
        }

        private void OnDocumentPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(DocumentViewModel.IsModified) ||
                e.PropertyName == nameof(DocumentViewModel.IsEditMode) ||
                e.PropertyName == nameof(DocumentViewModel.HasExternalConflict))
                RefreshTreeStates();
            if (e.PropertyName == nameof(DocumentViewModel.Title))
                this.RaisePropertyChanged(nameof(CurrentTitle));
            if (e.PropertyName == nameof(DocumentViewModel.IsEditMode))
                this.RaisePropertyChanged(nameof(IsEditMode));
            if (e.PropertyName == nameof(DocumentViewModel.CanEdit))
                this.RaisePropertyChanged(nameof(CanEditDocument));
        }

        public void CloseDocument()
        {
            var doc = _currentDocument;
            if (doc == null) return;
            doc.Saved -= OnDocumentSaved;
            doc.PropertyChanged -= OnDocumentPropertyChanged;
            CurrentDocument = null;
            SelectedHistory = null;
            RefreshTreeStates();
            StatusText = "Document closed";
        }

        private string DisplayPath(string filePath)
        {
            try
            {
                if (_currentMission != null && !string.IsNullOrEmpty(_currentMission.Dir))
                {
                    var relative = Path.GetRelativePath(_currentMission.Dir, filePath);
                    if (!string.IsNullOrEmpty(relative) && relative != ".." &&
                        !relative.StartsWith(".." + Path.DirectorySeparatorChar) &&
                        !relative.StartsWith(".." + Path.AltDirectorySeparatorChar))
                        return relative.Replace('\\', '/');
                }
            }
            catch { }
            return filePath;
        }

        private void RebuildRecentDocuments()
        {
            _ignoreHistorySelection = true;
            RecentDocuments.Clear();
            var recent = _currentMission == null ? null : _missions.GetRecentFiles(_currentMission.Id);
            if (recent != null)
            {
                foreach (var path in recent)
                {
                    if (!File.Exists(path)) continue;
                    RecentDocuments.Add(new DocumentHistoryItem(path, DisplayPath(path)));
                }
            }
            _selectedHistory = RecentDocuments.FirstOrDefault(x => PathsEqual(x.FilePath, _currentDocument?.FilePath));
            _ignoreHistorySelection = false;
            this.RaisePropertyChanged(nameof(SelectedHistory));
        }

        private void AddToHistory(string path)
        {
            if (_currentMission == null) return;
            var list = _missions.GetRecentFiles(_currentMission.Id);
            list.RemoveAll(p => PathsEqual(p, path));
            list.Insert(0, path);
            if (list.Count > MaxHistory) list.RemoveRange(MaxHistory, list.Count - MaxHistory);
            _missions.SetRecentFiles(_currentMission.Id, list);
            RebuildRecentDocuments();
        }

        private void OpenDocumentFromHistory(DocumentHistoryItem item)
        {
            if (PathsEqual(item.FilePath, _currentDocument?.FilePath)) return;
            if (!File.Exists(item.FilePath))
            {
                StatusText = "File no longer exists";
                return;
            }
            OpenDocument(item.FilePath);
        }

        /// <summary>从当前任务的最近文档列表移除单条（不删文件）。</summary>
        public void RemoveRecentDocument(string path)
        {
            if (_currentMission == null) return;
            var list = _missions.GetRecentFiles(_currentMission.Id);
            list.RemoveAll(p => PathsEqual(p, path));
            _missions.SetRecentFiles(_currentMission.Id, list);
            RebuildRecentDocuments();
            StatusText = "Removed from recent documents";
        }

        public void ClearHistory()
        {
            // 清空历史但保留当前已打开文档，避免下拉变成空白、当前文件失去上下文。
            if (_currentMission == null) return;
            var keep = _currentDocument?.FilePath;
            var list = string.IsNullOrEmpty(keep) ? new List<string>() : new List<string> { keep };
            _missions.SetRecentFiles(_currentMission.Id, list);
            RebuildRecentDocuments();
            StatusText = "History cleared (current document kept)";
        }

        // ============ 会话快照 / 回退 ============

        public void RefreshSessionSnapshots()
        {
            SessionSnapshots.Clear();
            if (_currentMission == null) return;
            foreach (var snapshot in SpecAgent.ListSnapshots(_currentMission.SessionsDir))
                SessionSnapshots.Add(snapshot);
        }

        private async Task RollbackToAsync(SessionSnapshot snapshot)
        {
            EnsureAgentCreated();
            if (_agent == null) return;
            // 回退前先把当前状态留成草稿（take back），再恢复目标快照并生成新分支。
            Core.State.AppLog.Write("rollback to: " + snapshot.Label);
            await _agent.SaveSnapshotAsync(CoreText.T("ui.snapshotBeforeRollback"));
            await _agent.RestoreSnapshotAsync(snapshot.FilePath);
            RefreshSessionSnapshots();
            StatusText = "Rolled back to " + snapshot.Label + " (draft kept)";
        }

        /// <summary>刷新归档会话列表（供会话标题下拉显示）。</summary>
        public void RefreshArchivedSessions()
        {
            ArchivedSessions.Clear();
            if (_currentMission == null) return;
            foreach (var a in Core.Agent.ArchivedSession.ListAll(_currentMission.SessionArchiveDir))
                ArchivedSessions.Add(a);
        }

        /// <summary>
        /// 切换到归档会话：先询问确认（切换会丢弃当前未归档的会话内容——想保留请手动点 ＋），
        /// 确认后恢复 MAF 会话、回填对话记录、更新当前会话 id。sessionCounter 只增不减，避免 id 冲突。
        /// </summary>
        private async Task SwitchToSessionAsync(Core.Agent.ArchivedSession target)
        {
            if (_currentMission == null || IsRunning) return;

            var ok = await ShowConfirmDialogAsync(
                CoreText.T("ui.switchSessionConfirm", target.Id),
                CoreText.T("ui.switch"), CoreText.T("ui.cancel"));
            if (!ok) return;

            EnsureAgentCreated();
            if (_agent == null) return;
            if (UseAcp) CloseAcp();
            await _agent.RestoreArchivedSessionAsync(target);

            _currentSessionId = target.Id;
            var meta = _missions.LoadMeta(_currentMission.Id);
            if (meta != null)
            {
                meta.CurrentSessionId = target.Id;
                meta.UpdatedAtUtc = DateTime.UtcNow.ToString("o");
                _missions.SaveMeta(_currentMission.Id, meta);
            }

            while (_pendingEvents.TryDequeue(out _)) { }
            AgentLog.Clear();
            foreach (var line in target.Transcript)
                AgentLog.Append(new AgentEvent { Type = AgentEventType.Thought, Text = line });
            RefreshSessionSnapshots();
            RefreshArchivedSessions();
            this.RaisePropertyChanged(nameof(SessionTitle));
            if (UseAcp) FireAndForget(async () => await EnsureAcpAsync(CancellationToken.None), "ACP after session switch");
            StatusText = "Switched to " + target.Id;
        }

        /// <summary>
        /// 开启新会话：归档当前会话到 archive/s-NNNN.json，再清空对话与日志。
        /// 一个 mission 同时只有一个会话，计数字段持久化在 meta.json。
        /// </summary>
        private async Task NewSessionAsync()
        {
            if (_currentMission == null) return;
            if (IsRunning)
            {
                StatusText = "Stop the current run before starting a new session";
                return;
            }
            var archived = _currentSessionId;
            // 内置 agent：归档当前会话（含对话与任务状态）。
            EnsureAgentCreated();
            if (_agent != null && !string.IsNullOrEmpty(archived))
                await _agent.ArchiveSessionAsync(archived, _currentMission.SessionArchiveDir,
                    AgentLog.Entries.Select(e => e.Text).ToList());
            // ACP：关闭旧会话，下次运行时按需新建。
            if (UseAcp) CloseAcp();

            var meta = _missions.LoadMeta(_currentMission.Id) ?? new Core.Mission.MissionMeta { Id = _currentMission.Id };
            var next = meta.SessionCounter + 1;
            if (next > 9999) next = 1; // 4 位计数循环
            _currentSessionId = "s-" + next.ToString("D4");
            meta.SessionCounter = next;
            meta.CurrentSessionId = _currentSessionId;
            meta.UpdatedAtUtc = DateTime.UtcNow.ToString("o");
            _missions.SaveMeta(_currentMission.Id, meta);

            // 内置 agent 切换到全新会话对象；任务状态（阶段/待办）保留。
            if (_agent != null) await _agent.StartNewSessionAsync();
            while (_pendingEvents.TryDequeue(out _)) { }
            AgentLog.Clear();
            RefreshSessionSnapshots();
            RefreshArchivedSessions();
            this.RaisePropertyChanged(nameof(SessionTitle));
            if (UseAcp) FireAndForget(async () => await EnsureAcpAsync(CancellationToken.None), "ACP after new session");
            StatusText = "New session " + _currentSessionId + (string.IsNullOrEmpty(archived) ? "" : " (" + archived + " archived)");
        }

        /// <summary>重建文件树：只把顶层节点放进 FileTree，子节点由 TreeDataTemplate 的 Children 展示。</summary>
        /// <summary>重建文件树（手动刷新按钮也调用）。</summary>
        public void RefreshFileTree()
        {
            // 先记住会话中的展开状态，重建后按路径恢复，避免折叠状态丢失。
            var sessionExpanded = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
            foreach (var node in AllNodes(FileTree))
                if (node.IsDirectory) sessionExpanded[node.FullPath] = node.IsExpanded;
            var configExpanded = new HashSet<string>(_settings.Ui.ExpandedDirs, StringComparer.OrdinalIgnoreCase);

            FileTreeNode? root = null;
            if (_currentMission != null && Directory.Exists(_currentMission.Dir))
                root = FileTreeNode.Build(_currentMission.Dir);

            FileTree.Clear();
            if (root != null)
            {
                foreach (var child in root.Children)
                {
                    ApplyExpanded(child, sessionExpanded, configExpanded);
                    FileTree.Add(child);
                }
            }
            RefreshTreeStates();
        }

        // ============ 文件树操作：新建 / 重命名 ============

        private FileTreeNode? _renamingNode;
        private string _renamingOriginal = "";
        /// <summary>开始重命名：记录原名（TextBox 的 TwoWay 绑定会实时改 node.Name，提交/取消据此判断）。</summary>
        public void BeginRename(FileTreeNode node)
        {
            if (node == null) return;
            _renamingNode = node;
            _renamingOriginal = node.Name;
            node.IsRenaming = true;
        }

        /// <summary>提交重命名：newName 来自 TextBox.Text；失败或未变则恢复原名。</summary>
        public bool CommitRename(FileTreeNode node, string newName)
        {
            node.IsRenaming = false;
            if (_renamingNode != node) return true; // 失焦时已非当前节点，不处理
            _renamingNode = null;
            if (string.IsNullOrWhiteSpace(newName) || newName.Trim() == _renamingOriginal)
            {
                node.Name = _renamingOriginal;
                return true;
            }
            // TextBox 的 TwoWay 绑定已把 node.Name 改成新值，先恢复原名再走 RenameNode（它按原名比对）。
            node.Name = _renamingOriginal;
            var ok = RenameNode(node, newName.Trim());
            if (!ok) node.Name = _renamingOriginal;
            return ok;
        }

        /// <summary>取消重命名：恢复 node.Name 为原名。</summary>
        public void CancelRename(FileTreeNode node)
        {
            node.IsRenaming = false;
            if (_renamingNode == node)
            {
                node.Name = _renamingOriginal;
                _renamingNode = null;
            }
        }

        /// <summary>在指定目录（null=任务根）下新建文件夹；返回新节点供 UI 进入重命名。</summary>
        public FileTreeNode? CreateFolder(string? parentDir)
        {
            if (_currentMission == null) return null;
            var parent = string.IsNullOrEmpty(parentDir) ? _currentMission.Dir : parentDir;
            try
            {
                var name = UniqueName(parent, CoreText.T("ui.newFolder"), isDirectory: true, "");
                var path = Path.Combine(parent, name);
                Directory.CreateDirectory(path);
                StatusText = "Created folder: " + name;
                // 直接插入节点，不重建整棵树——重建会销毁可视化元素，导致刚进入的重命名输入框来不及输入。
                return InsertNode(path, isDirectory: true);
            }
            catch (Exception ex) { StatusText = "Create folder failed: " + ex.Message; return null; }
        }

        /// <summary>在指定目录（null=任务根）下新建空白文件；返回新节点供 UI 进入重命名。</summary>
        public FileTreeNode? CreateFile(string? parentDir)
        {
            if (_currentMission == null) return null;
            var parent = string.IsNullOrEmpty(parentDir) ? _currentMission.Dir : parentDir;
            try
            {
                var name = UniqueName(parent, CoreText.T("ui.newFile"), isDirectory: false, ".md");
                var path = Path.Combine(parent, name);
                File.WriteAllText(path, "", new System.Text.UTF8Encoding(false));
                StatusText = "Created file: " + name;
                return InsertNode(path, isDirectory: false);
            }
            catch (Exception ex) { StatusText = "Create file failed: " + ex.Message; return null; }
        }

        /// <summary>把新建节点插入树（目录在前、文件在后，各自按名排序），不重建整棵树。</summary>
        private FileTreeNode? InsertNode(string path, bool isDirectory)
        {
            var name = Path.GetFileName(path);
            var node = new FileTreeNode(name, path, isDirectory);
            var parentDir = Path.GetDirectoryName(path);
            var parentNode = AllNodes(FileTree).FirstOrDefault(n => n.IsDirectory && PathsEqual(n.FullPath, parentDir));
            var siblings = parentNode?.Children ?? FileTree;
            if (parentNode != null) parentNode.IsExpanded = true;
            var idx = 0;
            if (isDirectory)
            {
                while (idx < siblings.Count && siblings[idx].IsDirectory &&
                       string.Compare(siblings[idx].Name, name, StringComparison.OrdinalIgnoreCase) < 0) idx++;
            }
            else
            {
                while (idx < siblings.Count && siblings[idx].IsDirectory) idx++;
                var firstFile = idx;
                while (idx < siblings.Count &&
                       string.Compare(siblings[idx].Name, name, StringComparison.OrdinalIgnoreCase) < 0) idx++;
                if (idx == firstFile) idx = siblings.Count;
            }
            siblings.Insert(idx, node);
            // 同步轮询快照：否则 1s 轮询认为树有变化而重建，正在改名的输入框会被销毁。
            _treeSnapshot.Add(path);
            RefreshTreeStates();
            return node;
        }

        /// <summary>重命名节点（写磁盘 + 更新当前文档路径）。返回是否成功。</summary>
        public bool RenameNode(FileTreeNode node, string newName)
        {
            if (_currentMission == null || string.IsNullOrWhiteSpace(newName)) return false;
            newName = newName.Trim();
            if (newName.Contains('/') || newName.Contains('\\') || newName == "." || newName == "..")
            {
                StatusText = "Invalid name";
                return false;
            }
            if (newName == node.Name) return true;
            var parent = Path.GetDirectoryName(node.FullPath)!;
            var newPath = Path.Combine(parent, newName);
            if (File.Exists(newPath) || Directory.Exists(newPath))
            {
                StatusText = "Name already exists";
                return false;
            }
            try
            {
                if (node.IsDirectory) Directory.Move(node.FullPath, newPath);
                else File.Move(node.FullPath, newPath);
                // 若重命名的是当前打开的文档，更新其路径与标题。
                var doc = CurrentDocument;
                if (doc != null && PathsEqual(doc.FilePath, node.FullPath))
                {
                    doc.UpdatePath(newPath);
                }
                StatusText = "Renamed to: " + newName;
                RefreshFileTree();
                return true;
            }
            catch (Exception ex) { StatusText = "Rename failed: " + ex.Message; return false; }
        }

        // ============ 文件树：复制 / 粘贴 / 删除 ============

        /// <summary>
        /// 把系统剪贴板里的文件路径粘贴到目标目录（文件树 Ctrl+V / 右键粘贴共用）。
        /// 同名拒绝、不覆盖，目录递归复制；目标必须在任务目录内。
        /// </summary>
        public async Task PastePathsAsync(IReadOnlyList<string> sourcePaths, FileTreeNode targetNode)
        {
            if (_currentMission == null || sourcePaths.Count == 0) return;

            // 目标是文件则取父目录；目标是目录则用自身。
            var targetDir = targetNode.IsDirectory
                ? targetNode.FullPath : Path.GetDirectoryName(targetNode.FullPath);
            if (string.IsNullOrEmpty(targetDir)) return;
            targetDir = ResolveInMission(targetDir) ?? "";
            if (targetDir == "") { StatusText = CoreText.T("ui.pasteTargetInvalid"); return; }

            var done = 0;
            foreach (var source in sourcePaths)
            {
                var isDir = Directory.Exists(source);
                if (!PathExists(source, isDir)) { StatusText = CoreText.T("ui.pasteSourceMissing", source); continue; }

                // 拒绝把目录粘贴到它自己的子目录里（否则递归复制会把新副本再复制一遍）。
                if (isDir)
                {
                    var rel = Path.GetRelativePath(source, targetDir);
                    if (!Path.IsPathRooted(rel) && rel != "." &&
                        !rel.StartsWith(".." + Path.DirectorySeparatorChar) &&
                        !rel.StartsWith(".." + Path.AltDirectorySeparatorChar))
                    {
                        StatusText = CoreText.T("ui.pasteIntoSelf");
                        continue;
                    }
                }

                var name = isDir
                    ? Path.GetFileName(source.TrimEnd(Path.DirectorySeparatorChar))
                    : Path.GetFileName(source);
                var dest = Path.Combine(targetDir, name);
                if (PathExists(dest, isDir)) { StatusText = CoreText.T("ui.pasteNameConflict", name); continue; }
                try
                {
                    var from = source;
                    var to = dest;
                    var recursive = isDir;
                    await Task.Run(() =>
                    {
                        if (recursive) CopyDirectoryRecursive(from, to);
                        else File.Copy(from, to);
                    });
                    done++;
                }
                catch (Exception ex) { StatusText = "Paste failed: " + ex.Message; }
            }
            if (done > 0)
            {
                StatusText = "Pasted " + done + " item(s)";
                RefreshFileTree();
            }
        }

        private static bool PathExists(string path, bool isDirectory)
            => isDirectory ? Directory.Exists(path) : File.Exists(path);

        private static void CopyDirectoryRecursive(string srcDir, string destDir)
        {
            Directory.CreateDirectory(destDir);
            foreach (var file in Directory.GetFiles(srcDir))
                File.Copy(file, Path.Combine(destDir, Path.GetFileName(file)));
            foreach (var dir in Directory.GetDirectories(srcDir))
                CopyDirectoryRecursive(dir, Path.Combine(destDir, Path.GetFileName(dir)));
        }

        /// <summary>删除节点（目录递归），先确认；删除当前文档时先关闭它。</summary>
        public async Task DeleteNodeAsync(FileTreeNode node)
        {
            if (_currentMission == null) return;
            var target = ResolveInMission(node.FullPath);
            if (target == null) { StatusText = CoreText.T("ui.invalidPath"); return; }

            var ok = await ShowConfirmDialogAsync(
                CoreText.T("ui.deleteConfirm", node.Name, node.IsDirectory ? CoreText.T("ui.deleteDirHint") : ""),
                CoreText.T("ui.delete"), CoreText.T("ui.cancel"));
            if (!ok) return;

            try
            {
                if (!PathExists(target, node.IsDirectory)) { StatusText = CoreText.T("ui.fileMissing"); return; }
                if (!node.IsDirectory && CurrentDocument != null &&
                    PathsEqual(CurrentDocument.FilePath, target))
                    CloseDocument();
                var recycled = Core.State.FileDeletion.Delete(target, node.IsDirectory);
                StatusText = recycled ? "Deleted to recycle bin: " + node.Name : "Deleted: " + node.Name;
                RefreshFileTree();
            }
            catch (Exception ex) { StatusText = "Delete failed: " + ex.Message; }
        }

        private static string UniqueName(string parent, string baseName, bool isDirectory, string extension)
        {
            var name = baseName + extension;
            var i = 1;
            while (Directory.Exists(Path.Combine(parent, name)) || File.Exists(Path.Combine(parent, name)))
                name = baseName + i++ + extension;
            return name;
        }

        private FileTreeNode? FindNode(string fullPath)
        {
            foreach (var n in AllNodes(FileTree))
                if (string.Equals(n.FullPath, fullPath, StringComparison.OrdinalIgnoreCase)) return n;
            return null;
        }

        /// <summary>递归恢复目录展开状态：会话中改过的优先，其次用配置里的记录。</summary>
        private static void ApplyExpanded(
            FileTreeNode node,
            IReadOnlyDictionary<string, bool> sessionExpanded,
            IReadOnlySet<string> configExpanded)
        {
            if (node.IsDirectory)
                node.IsExpanded = sessionExpanded.TryGetValue(node.FullPath, out var wasExpanded)
                    ? wasExpanded : configExpanded.Contains(node.FullPath);
            foreach (var child in node.Children)
                ApplyExpanded(child, sessionExpanded, configExpanded);
        }

        /// <summary>当前文件蓝色、未保存橘色、冲突红色；祖先目录浅蓝。</summary>
        private void RefreshTreeStates()
        {
            var doc = _currentDocument;
            var activePath = doc?.FilePath ?? "";
            var dirty = doc?.IsModified ?? false;
            var conflict = doc?.HasExternalConflict ?? false;

            var ancestors = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (!string.IsNullOrEmpty(activePath))
            {
                var dir = Path.GetDirectoryName(activePath);
                while (!string.IsNullOrEmpty(dir))
                {
                    ancestors.Add(dir);
                    dir = Path.GetDirectoryName(dir);
                }
            }

            foreach (var node in AllNodes(FileTree))
            {
                var isActive = !node.IsDirectory && PathsEqual(node.FullPath, activePath);
                var contains = node.IsDirectory && ancestors.Contains(node.FullPath);
                node.SetState(isActive, isActive && dirty, isActive && conflict, contains);
            }
        }

        /// <summary>打开文档时展开其祖先目录（含嵌套目录，无需容器已生成）。</summary>
        private void ExpandAncestors(string filePath)
        {
            var dir = Path.GetDirectoryName(filePath);
            while (!string.IsNullOrEmpty(dir))
            {
                var node = AllNodes(FileTree).FirstOrDefault(n => n.IsDirectory && PathsEqual(n.FullPath, dir));
                if (node != null) node.IsExpanded = true;
                dir = Path.GetDirectoryName(dir);
            }
        }

        private static IEnumerable<FileTreeNode> AllNodes(IEnumerable<FileTreeNode> nodes)
        {
            foreach (var node in nodes)
            {
                yield return node;
                foreach (var child in AllNodes(node.Children)) yield return child;
            }
        }

        /// <summary>用户主动操作（删除/切换会话等）的独立确认对话框；agent 工具审批仍走会话区内联。</summary>
        private static async Task<bool> ShowConfirmDialogAsync(string message, string yes, string no)
        {
            var main = (Avalonia.Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.MainWindow;
            if (main == null) return false;
            return await Dispatcher.UIThread.InvokeAsync(async () =>
                await new ConfirmWindow(message, yes, no).ShowDialog<bool>(main));
        }

        // ============ 内联审批 / 提问 ============

        /// <summary>策略审批：请求内容写进会话上下文，按钮显示在输入框上方；无窗口时自动放行。</summary>
        private Task<bool> ConfirmAsync(ApprovalRequest req)
        {
            if ((Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.MainWindow == null)
            {
                _pendingEvents.Enqueue(new AgentEvent
                {
                    Type = AgentEventType.Thought,
                    Text = "Confirm (no window, auto-approve): " + req.Tool + " - " + req.Description
                });
                return Task.FromResult(true);
            }

            // Always 只按资源规则放行，且敏感/环境/系统类操作不参与记忆。
            if (req.CanAlways && req.RuleKey.Length > 0 &&
                _settings.AlwaysApprovedRules.Any(r => string.Equals(r, req.RuleKey, StringComparison.OrdinalIgnoreCase)))
            {
                _pendingEvents.Enqueue(new AgentEvent
                {
                    Type = AgentEventType.Thought,
                    Text = UiText.Instance.AutoApprovedText + ": " + req.RuleKey
                });
                return Task.FromResult(true);
            }

            Core.State.AppLog.Write($"approval required tool={req.Tool} category={req.Category} reason={req.Reason} rule={req.RuleKey}");
            var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var text = CoreText.T("ui.approvalRequest", req.Category, req.Reason, req.Tool, req.Description);
            Dispatcher.UIThread.Post(() =>
            {
                AgentLog.Append(new AgentEvent { Type = AgentEventType.Thought, Text = text });
                SettlePreviousInteraction();
                _pendingApproval = tcs;
                _pendingApprovalTool = req.Tool;
                _pendingApprovalRule = req.CanAlways ? req.RuleKey : "";
                InteractionText = text;
                InteractionChoices.Clear();
                IsApproval = true;
                IsQuestion = false;
                this.RaisePropertyChanged(nameof(HasPendingInteraction));
                StatusText = "Approval required";
            });
            return tcs.Task;
        }

        /// <summary>agent 提问：问题写进会话上下文，选项按钮与回答框显示在输入框上方。</summary>
        private Task<string> AskUserAsync(string question, string choices)
        {
            var tcs = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            var text = "❓ " + question;
            Dispatcher.UIThread.Post(() =>
            {
                AgentLog.Append(new AgentEvent { Type = AgentEventType.Thought, Text = text });
                SettlePreviousInteraction();
                _pendingQuestion = tcs;
                InteractionText = text;
                InteractionChoices.Clear();
                foreach (var choice in choices.Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                    InteractionChoices.Add(choice);
                IsApproval = false;
                IsQuestion = true;
                this.RaisePropertyChanged(nameof(HasPendingInteraction));
                StatusText = "Waiting for answer";
            });
            return tcs.Task;
        }

        /// <summary>
        /// 新交互到来前先结清上一个未决请求：审批默认拒绝、提问默认取消。
        /// 避免并行工具调用（如 ask_user 与需审批工具同时触发）覆盖字段后，先到的 TCS 永久挂起。
        /// </summary>
        private void SettlePreviousInteraction()
        {
            if (_pendingApproval != null)
            {
                _pendingApproval.TrySetResult(false);
                _pendingApproval = null;
                Core.State.AppLog.Write("previous approval settled (superseded)");
            }
            if (_pendingQuestion != null)
            {
                _pendingQuestion.TrySetResult("(cancelled)");
                _pendingQuestion = null;
                Core.State.AppLog.Write("previous question settled (superseded)");
            }
        }

        private void ClearInteraction()
        {
            InteractionText = "";
            InteractionChoices.Clear();
            _pendingApprovalTool = "";
            _pendingApprovalRule = "";
            IsApproval = false;
            IsQuestion = false;
            this.RaisePropertyChanged(nameof(HasPendingInteraction));
        }

        private void CancelPendingInteractions()
        {
            _pendingApproval?.TrySetResult(false);
            _pendingApproval = null;
            _pendingQuestion?.TrySetResult("(cancelled)");
            _pendingQuestion = null;
            Dispatcher.UIThread.Post(ClearInteraction);
        }

        public void Approve() => CompleteApproval(true);

        public void ApproveAlways()
        {
            var rule = _pendingApprovalRule;
            if (!string.IsNullOrEmpty(rule) &&
                !_settings.AlwaysApprovedRules.Any(r => string.Equals(r, rule, StringComparison.OrdinalIgnoreCase)))
            {
                _settings.AlwaysApprovedRules.Add(rule);
                SaveSettings();
            }
            Core.State.AppLog.Write("approval always rule=" + rule + " tool=" + _pendingApprovalTool);
            CompleteApproval(true);
        }

        public void Deny() => CompleteApproval(false);

        private void CompleteApproval(bool approved)
        {
            var tcs = _pendingApproval;
            if (tcs == null) return;
            var tool = _pendingApprovalTool;
            _pendingApproval = null;
            ClearInteraction();
            tcs.TrySetResult(approved);
            Core.State.AppLog.Write($"approval decided tool={tool} approved={approved}");
            StatusText = approved ? "Approved" : "Denied";
        }

        public void SubmitAnswer(string answer)
        {
            var tcs = _pendingQuestion;
            if (tcs == null) return;
            _pendingQuestion = null;
            ClearInteraction();
            tcs.TrySetResult(string.IsNullOrWhiteSpace(answer) ? "(no answer)" : answer);
            StatusText = "Answer sent";
        }

        /// <summary>最近任务列表（供工具栏 🕘 弹出菜单显示路径，由用户选择打开）。</summary>
        public List<RecentMissionItem> GetRecentMissions(int count = 10)
            => _missions.GetRecent(count).Select(m => new RecentMissionItem(m.Id, m.RootPath)).ToList();

        /// <summary>打开用户从最近任务列表选中的任务。</summary>
        public void OpenRecentMission(RecentMissionItem item)
        {
            if (item == null) return;
            try
            {
                SetMission(_missions.GetPaths(item.Id));
                StatusText = "Opened recent mission - select a file to view";
            }
            catch (Exception ex)
            {
                StatusText = "Open recent mission failed: " + ex.Message;
                AppLog.Write("open recent failed: " + ex.Message);
            }
        }

        /// <summary>从最近任务菜单隐藏指定任务（仅隐藏显示，任务文件保留）。</summary>
        public void HideRecentMission(string id)
        {
            _missions.SetRecentVisibility(id, false);
            StatusText = "Removed from recent missions";
            AppLog.Write("recent mission hidden: " + id);
        }

        /// <summary>兼容旧调用（如命令绑定）：默认打开最近一次 mission。</summary>
        public void OpenHistory()
        {
            var recent = GetRecentMissions(5);
            if (recent.Count == 0)
            {
                StatusText = "No recent missions";
                return;
            }
            OpenRecentMission(recent[0]);
        }

        public void EnsureAgentCreated()
        {
            if (_agent != null || _currentMission == null) return;
            var llm = new LlmClient(_settings.Llm);
            _agent = new SpecAgent(
                llm,
                new MissionTools(_currentMission.Dir, _settings.Shell,
                    onAskUser: (question, choices) => AskUserAsync(question, choices),
                    shellOutputDir: System.IO.Path.Combine(
                        System.IO.Path.GetDirectoryName(_currentMission.SessionsDir)!, "shell-output")),
                e =>
                {
                    // 完成事件属于 UI 状态，不进 AI 会话上下文。
                    if (e.Type == AgentEventType.Done)
                        SetStatus(e.Text);
                    else
                        _pendingEvents.Enqueue(e);
                    return Task.CompletedTask;
                },
                onApproval: async req => await ConfirmAsync(req),
                sessionsDir: _currentMission.SessionsDir);
            _agent.Mode = _settings.AgentMode;
            _agent.StateFilePath = _currentMission.StateFile;
            _agent.TakeSteer = TakeSteerMessage;
            _agent.JobStarted += _ => Dispatcher.UIThread.Post(RefreshBackgroundJobs);
            _agent.JobFinished += _ => Dispatcher.UIThread.Post(RefreshBackgroundJobs);
            var state = SpecAgent.LoadState(_currentMission.StateFile);
            if (state != null) _agent.RestoreFrom(state);
        }
    }

    /// <summary>简化 settings 包装。</summary>
    public class AppSettingsStore
    {
        public Core.State.AppSettings Load() => Core.State.AppSettings.Load();
    }
}
