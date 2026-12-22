using System.Collections.Generic;
using System.ComponentModel;

namespace SpecMission.UI.Localization
{
    /// <summary>
    /// 界面文案。默认英文，可切换中文；语言保存在 config.json 的 ui.language。
    /// XAML 用 {Binding MissionButton, Source={x:Static loc:UiText.Instance}} 绑定。
    /// </summary>
    public sealed class UiText : INotifyPropertyChanged
    {
        public static UiText Instance { get; } = new UiText();

        private string _language = "en";

        public string Language
        {
            get => _language;
            private set
            {
                if (_language == value) return;
                _language = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Language)));
                OnAllChanged();
            }
        }

        private static readonly Dictionary<string, Dictionary<string, string>> Strings = new()
        {
            ["en"] = new()
            {
                ["mission"] = "Mission",
                ["openMission"] = "Open / create mission",
                ["closeMission"] = "Close mission",
                ["files"] = "Mission Files",
                ["log"] = "Agent Log",
                ["empty"] = "No mission open.\n\nClick \"Mission\" in the toolbar to create one, or open a recent mission.",
                ["selectFile"] = "Select a file from the tree to view or edit.",
                ["save"] = "Save",
                ["saveTip"] = "Save (Ctrl+S)",
                ["edit"] = "Preview / Edit",
                ["history"] = "Document history",
                ["clearHistory"] = "Clear history",
                ["closeDoc"] = "Close document",
                ["selectFolder"] = "Select mission root folder",
                ["answer"] = "Type your answer...",
                ["sendAnswer"] = "Send answer",
                ["sessionHistory"] = "Session history / rollback",
                ["archivedSession"] = "Switch archived session",
                ["newSession"] = "New session",
                ["once"] = "Once",
                ["always"] = "Always",
                ["reject"] = "Reject",
                ["autoApproved"] = "Auto-approved (always allowed)",
                ["input"] = "Send note to agent...",
                ["sendTip"] = "Send note (Enter)",
                ["stopTip"] = "Stop current run",
                ["filesTip"] = "Show / hide file tree",
                ["agentTip"] = "Show / hide conversation",
                ["langTip"] = "Switch language (EN / 中文)",
                ["configTip"] = "Open configuration",
                ["aboutTip"] = "About SpecMission",
                ["moreTip"] = "More",
                ["exit"] = "Exit",
                ["resume"] = "Resume interrupted run",
                ["dismissRecovery"] = "Dismiss interrupted run",
                ["compactTip"] = "Context usage - click to compact",
                ["compactRule"] = "Compact (rules, no model)",
                ["compactModel"] = "Compact (model summary)",
                ["theme"] = "Theme: Light / Dark",
                ["backend"] = "Agent backend: Builtin / ACP (opencode)",
                ["refreshTree"] = "Refresh file tree",
                ["configTitle"] = "Configuration",
                ["aboutTitle"] = "About SpecMission",
                ["aboutBody"] = "SpecMission v0.1.0\nAuthor: YicherD\nA spec-driven agent executor.",
                ["save"] = "Save",
                ["cancel"] = "Cancel",
                ["confirmTitle"] = "Confirm dangerous action",
                ["confirmBody"] = "The agent requests to run:",
                ["allow"] = "Allow",
                ["deny"] = "Deny",
                ["thought"] = "Text",
                ["reasoning"] = "Reasoning",
                ["toolCall"] = "Tool",
                ["toolResult"] = "Result",
                ["phase"] = "Phase",
                ["error"] = "Error",
                ["done"] = "Done",
                ["info"] = "Info",
                // Core 层会话提示（经 CoreText 桥接，随界面语言切换）
                ["core.permDenied"] = "Denied",
                ["core.permAutoApproved"] = "Auto-approved",
                ["core.permApproved"] = "Approved",
                ["core.permRejected"] = "Rejected",
                ["core.reasonInternalTool"] = "Internal tool",
                ["core.reasonNetwork"] = "Network access",
                ["core.reasonUnknownTool"] = "Unknown tool needs confirmation",
                ["core.reasonNoPath"] = "No path argument",
                ["core.reasonSystemDenied"] = "System path denied",
                ["core.reasonCredential"] = "Credential file needs confirmation",
                ["core.reasonOutsideMission"] = "Outside mission directory",
                ["core.reasonInMission"] = "Within mission directory",
                ["core.reasonSystemOp"] = "System operation denied",
                ["core.reasonEnvOp"] = "Software environment operation needs confirmation",
                ["core.reasonEval"] = "eval / Invoke-Expression cannot be statically verified",
                ["core.reasonCdSystem"] = "cd to system path",
                ["core.reasonCdOutside"] = "cd outside mission directory",
                ["core.reasonDynamicPath"] = "Dynamic path cannot be statically verified",
                ["core.reasonCmdOutside"] = "Command accesses outside mission directory",
                ["core.reasonCmdDynamic"] = "Command contains dynamic path operand",
                ["core.reasonCmdInMission"] = "Command within mission directory",
                ["core.loopToolRepeat"] = "Same tool called {0} times in a row: {1} {2}",
                ["core.loopTextRepeat"] = "Verbatim text repeated {0} times in recent output",
                ["core.approvalRoundsLimit"] = "Approval rounds exceeded {0}, stopping this turn to avoid spinning",
                ["core.compactNoSession"] = "No session to compact",
                ["core.compactNotNeeded"] = "Context within limit, no compaction needed",
                ["core.compactNoGain"] = "Compaction did not reduce context; original session kept",
                ["core.compactBefore"] = "Before compaction",
                ["core.compactAfter"] = "After compaction ({0})",
                ["core.compactDone"] = "Context compacted ({0}): {1}->{2} messages, {3}->{4} chars",
                ["core.compactFailed"] = "Compaction failed, original session kept: {0}",
                ["core.bgStarted"] = "Background command started: {0} [{1}]",
                ["core.bgCompleted"] = "Background command completed: {0}\nOutput (shell): {1}",
                ["core.askUser"] = "Ask the user a question and wait for an answer; separate choices with |",
                ["ui.errorPrefix"] = "Error: ",
                ["ui.acpNoImage"] = "Current ACP agent does not support image input (promptCapabilities.image=false)",
                ["ui.recoveryHint"] = "Previous run was interrupted, resume from the '...' menu",
                ["ui.restoreDone"] = "Session restored from latest snapshot, continue with your instructions",
                ["ui.restoreDoneEvent"] = "Session restored from interrupted run, continue with your instructions.",
                ["ui.stopRequested"] = "Stop requested for background command",
                ["ui.loopPaused"] = "! Possible loop paused: {0}",
                ["ui.loopAsk"] = "! Possible loop detected: {0}\nCurrent turn interrupted, continue?",
                ["ui.continue"] = "Continue",
                ["ui.stop"] = "Stop",
                ["ui.continueTask"] = "Please continue the previous task.",
                ["ui.restoredQueued"] = "Restored {0} queued message(s)",
                ["ui.queuedPriority"] = "Queued (priority)",
                ["ui.queued"] = "Queued",
                ["ui.sendNowMarked"] = "Marked to send now, will apply at a safe point",
                ["ui.queuedCancelled"] = "Queued message cancelled",
                ["ui.acpStartFailed"] = "ACP start failed: {0}",
                ["ui.acpAgentRequest"] = "ACP agent requests operation",
                ["ui.openedExisting"] = "Opened existing mission for this directory",
                ["ui.snapshotCreated"] = "Mission created",
                ["ui.savedOversized"] = "Saved (file over 2 MiB, read-only on next open)",
                ["ui.snapshotBeforeRollback"] = "Draft before rollback",
                ["ui.switchSessionConfirm"] = "Switch to {0}? Unarchived current session content will be lost (use + New session first to keep it).",
                ["ui.switch"] = "Switch",
                ["ui.newFolder"] = "New folder",
                ["ui.newFile"] = "New file",
                ["ui.pasteTargetInvalid"] = "Paste target is outside the mission directory",
                ["ui.pasteSourceMissing"] = "Copy source no longer exists: {0}",
                ["ui.pasteIntoSelf"] = "Cannot paste a directory into itself",
                ["ui.pasteNameConflict"] = "An item with the same name already exists: {0}",
                ["ui.invalidPath"] = "Invalid path",
                ["ui.deleteConfirm"] = "Delete {0}?{1} (Windows: moved to recycle bin, recoverable)",
                ["ui.deleteDirHint"] = " Directory and its contents will be deleted.",
                ["ui.fileMissing"] = "File no longer exists",
                ["ui.approvalRequest"] = "! Approval request [{0}] {1}: {2} - {3}",
                ["ui.xamlOversized"] = "[xaml outline unavailable: file over 2MiB truncated]",
                ["ui.xamlParseFailed"] = "[xaml outline unavailable: invalid XML]",
                ["ui.listMarker"] = " <list>",
                ["ui.conditionalMarker"] = " <conditional>",
                ["ui.truncatedMarker"] = " ... (truncated: too many levels/nodes)",
                ["ui.confirm"] = "Confirm",
                ["ui.clipboardNoFiles"] = "No files in clipboard",
                ["ui.commandFailed"] = "Command failed: {0}",
                ["ui.delete"] = "Delete",
                ["ui.pickImageTip"] = "Attach image (or paste directly)",
                ["ui.recentTip"] = "Recent missions",
                ["ui.minimizeTip"] = "Minimize",
                ["ui.maximizeTip"] = "Maximize",
                ["ui.restoreTip"] = "Restore down",
                ["ui.closeWindowTip"] = "Close window",
                ["ui.providerModelTip"] = "Provider/Model",
                ["ui.agentModeTip"] = "Agent mode",
                ["ui.thinkingTip"] = "Thinking",
                ["ui.selectImage"] = "Select image",
                ["ui.copyTip"] = "Copy",
                ["ui.pasteTip"] = "Paste",
                ["ui.newFolderTip"] = "New folder",
                ["ui.newFileTip"] = "New file",
                ["ui.cancel"] = "Cancel",
                ["ui.tipLine"] = "Line",
                ["core.you"] = "You: ",
                ["core.snapshotSerializeFailed"] = "Failed to serialize session snapshot: ",
                ["core.rollbackTo"] = "Rolled back to ",
                ["core.cmdNotFoundHint"] = "\n[hint] Command or script path not found by shell; check config.shell and command spelling."
            },
            ["zh"] = new()
            {
                ["mission"] = "任务",
                ["openMission"] = "打开 / 创建任务",
                ["closeMission"] = "关闭任务",
                ["files"] = "Mission Files",
                ["log"] = "Agent 日志",
                ["empty"] = "尚未打开 Mission。\n\n点击工具栏「任务」创建，或打开历史任务。",
                ["selectFile"] = "从左侧文件树选择文件以查看或编辑。",
                ["save"] = "保存",
                ["saveTip"] = "保存 (Ctrl+S)",
                ["edit"] = "预览 / 编辑",
                ["history"] = "文档历史",
                ["clearHistory"] = "清空历史",
                ["closeDoc"] = "关闭文档",
                ["selectFolder"] = "选择任务根目录",
                ["answer"] = "输入回答...",
                ["sendAnswer"] = "发送回答",
                ["sessionHistory"] = "会话历史 / 回退",
                ["archivedSession"] = "切换归档会话",
                ["newSession"] = "新建会话",
                ["once"] = "仅此一次",
                ["always"] = "总是允许",
                ["reject"] = "拒绝",
                ["autoApproved"] = "已自动批准（总是允许）",
                ["input"] = "向 agent 发送提示...",
                ["sendTip"] = "发送（Enter）",
                ["stopTip"] = "停止当前运行",
                ["filesTip"] = "显示 / 隐藏文件树",
                ["agentTip"] = "显示 / 隐藏会话区",
                ["langTip"] = "切换语言（EN / 中文）",
                ["configTip"] = "打开配置",
                ["aboutTip"] = "关于 SpecMission",
                ["moreTip"] = "更多",
                ["exit"] = "退出",
                ["resume"] = "恢复被中断的运行",
                ["dismissRecovery"] = "忽略被中断的运行",
                ["compactTip"] = "上下文用量 - 点击压缩",
                ["compactRule"] = "压缩（规则，不用模型）",
                ["compactModel"] = "压缩（模型摘要）",
                ["theme"] = "主题：浅色 / 深色",
                ["backend"] = "Agent 后端：内置 / ACP (opencode)",
                ["refreshTree"] = "刷新文件树",
                ["configTitle"] = "配置",
                ["aboutTitle"] = "关于 SpecMission",
                ["aboutBody"] = "SpecMission v0.1.0\n作者：YicherD\n需求驱动的 agent 执行器。",
                ["save"] = "保存",
                ["cancel"] = "取消",
                ["confirmTitle"] = "确认危险操作",
                ["confirmBody"] = "Agent 请求执行：",
                ["allow"] = "允许",
                ["deny"] = "拒绝",
                ["thought"] = "正文",
                ["reasoning"] = "推理",
                ["toolCall"] = "工具",
                ["toolResult"] = "结果",
                ["phase"] = "阶段",
                ["error"] = "错误",
                ["done"] = "完成",
                ["info"] = "信息",
                // Core 层会话提示（经 CoreText 桥接，随界面语言切换）
                ["core.permDenied"] = "已禁止",
                ["core.permAutoApproved"] = "自动放行",
                ["core.permApproved"] = "已批准",
                ["core.permRejected"] = "已拒绝",
                ["core.reasonInternalTool"] = "内部工具",
                ["core.reasonNetwork"] = "网络访问",
                ["core.reasonUnknownTool"] = "未知工具需确认",
                ["core.reasonNoPath"] = "无路径参数",
                ["core.reasonSystemDenied"] = "系统路径禁止访问",
                ["core.reasonCredential"] = "凭据文件需确认",
                ["core.reasonOutsideMission"] = "任务目录外",
                ["core.reasonInMission"] = "任务目录内",
                ["core.reasonSystemOp"] = "系统级操作禁止",
                ["core.reasonEnvOp"] = "软件环境操作需确认",
                ["core.reasonEval"] = "eval / Invoke-Expression 无法静态确认",
                ["core.reasonCdSystem"] = "cd 到系统路径",
                ["core.reasonCdOutside"] = "cd 到任务目录外",
                ["core.reasonDynamicPath"] = "动态路径无法静态确认",
                ["core.reasonCmdOutside"] = "命令访问任务目录外",
                ["core.reasonCmdDynamic"] = "命令含动态路径操作数",
                ["core.reasonCmdInMission"] = "命令仅在任务目录内",
                ["core.loopToolRepeat"] = "同一工具连续调用 {0} 次：{1} {2}",
                ["core.loopTextRepeat"] = "相同文本片段在最近输出中逐字重复 {0} 次",
                ["core.approvalRoundsLimit"] = "审批轮次超过 {0}，已停止本轮以避免空转",
                ["core.compactNoSession"] = "无会话可压缩",
                ["core.compactNotNeeded"] = "上下文未超限，无需压缩",
                ["core.compactNoGain"] = "压缩未减少上下文，保留原会话",
                ["core.compactBefore"] = "压缩前",
                ["core.compactAfter"] = "压缩后 ({0})",
                ["core.compactDone"] = "上下文已压缩（{0}）：{1}→{2} 条，{3}→{4} 字符",
                ["core.compactFailed"] = "压缩失败，已保留原会话: {0}",
                ["core.bgStarted"] = "后台命令已启动: {0} [{1}]",
                ["core.bgCompleted"] = "后台命令完成: {0}\n输出(shell): {1}",
                ["core.askUser"] = "向用户提问并等待回答，choices 用 | 分隔多个选项",
                ["ui.errorPrefix"] = "操作失败: ",
                ["ui.acpNoImage"] = "当前 ACP agent 不支持图像输入（promptCapabilities.image=false）",
                ["ui.recoveryHint"] = "上次运行被中断，可从「⋯」菜单恢复",
                ["ui.restoreDone"] = "已从最近快照恢复会话，请继续输入指令",
                ["ui.restoreDoneEvent"] = "已从上次中断处恢复会话，请继续输入指令。",
                ["ui.stopRequested"] = "已请求停止后台命令",
                ["ui.loopPaused"] = "⛔ 疑似循环已暂停：{0}",
                ["ui.loopAsk"] = "⛔ 检测到疑似循环：{0}\n当前回合已中断，是否继续？",
                ["ui.continue"] = "继续",
                ["ui.stop"] = "停止",
                ["ui.continueTask"] = "请继续刚才的任务。",
                ["ui.restoredQueued"] = "已恢复 {0} 条排队消息",
                ["ui.queuedPriority"] = "已加入队列（优先发出）",
                ["ui.queued"] = "已加入队列",
                ["ui.sendNowMarked"] = "已标记立即发出，将在安全点生效",
                ["ui.queuedCancelled"] = "已取消排队消息",
                ["ui.acpStartFailed"] = "ACP 启动失败: {0}",
                ["ui.acpAgentRequest"] = "ACP agent 请求操作",
                ["ui.openedExisting"] = "已打开该目录的现有任务",
                ["ui.snapshotCreated"] = "任务创建",
                ["ui.savedOversized"] = "Saved (文件已超过 2 MiB，再次打开将只读)",
                ["ui.snapshotBeforeRollback"] = "回退前草稿",
                ["ui.switchSessionConfirm"] = "切换到 {0}？当前会话未归档的内容将丢失（如需保留请先点 ＋ 新会话）。",
                ["ui.switch"] = "切换",
                ["ui.newFolder"] = "新建文件夹",
                ["ui.newFile"] = "新建文件",
                ["ui.pasteTargetInvalid"] = "粘贴目标不在任务目录内",
                ["ui.pasteSourceMissing"] = "复制源已不存在: {0}",
                ["ui.pasteIntoSelf"] = "不能粘贴到源目录内部",
                ["ui.pasteNameConflict"] = "目标已存在同名项: {0}",
                ["ui.invalidPath"] = "无效路径",
                ["ui.deleteConfirm"] = "删除 {0}？{1}（Windows 下进回收站，可恢复）",
                ["ui.deleteDirHint"] = "目录及其内容将一并删除。",
                ["ui.fileMissing"] = "文件已不存在",
                ["ui.approvalRequest"] = "⚠ 审批请求 [{0}] {1}: {2} - {3}",
                ["ui.xamlOversized"] = "[xaml 轮廓不可用：文件超过 2MiB 已截断，无法完整解析]",
                ["ui.xamlParseFailed"] = "[xaml outline unavailable: 无法解析 XML]",
                ["ui.listMarker"] = " ⟨列表⟩",
                ["ui.conditionalMarker"] = " ⟨条件⟩",
                ["ui.truncatedMarker"] = " …（层级/节点过多已截断）",
                ["ui.confirm"] = "确认",
                ["ui.clipboardNoFiles"] = "剪贴板中没有文件",
                ["ui.commandFailed"] = "命令执行失败: {0}",
                ["ui.delete"] = "删除",
                ["ui.pickImageTip"] = "附加图片（也可直接粘贴）",
                ["ui.recentTip"] = "最近任务",
                ["ui.minimizeTip"] = "最小化",
                ["ui.maximizeTip"] = "最大化",
                ["ui.restoreTip"] = "还原",
                ["ui.closeWindowTip"] = "关闭窗口",
                ["ui.providerModelTip"] = "提供商/模型",
                ["ui.agentModeTip"] = "Agent 模式",
                ["ui.thinkingTip"] = "思考强度",
                ["ui.selectImage"] = "选择图片",
                ["ui.copyTip"] = "复制",
                ["ui.pasteTip"] = "粘贴",
                ["ui.newFolderTip"] = "新建文件夹",
                ["ui.newFileTip"] = "新建文件",
                ["ui.cancel"] = "取消",
                ["ui.tipLine"] = "行号",
                ["core.you"] = "你: ",
                ["core.snapshotSerializeFailed"] = "会话快照序列化失败: ",
                ["core.rollbackTo"] = "回滚到 ",
                ["core.cmdNotFoundHint"] = "\n[hint] 命令或脚本路径未被 shell 找到；检查 config.shell 与命令拼写。"
            }
        };

        private string Get(string key)
            => Strings.TryGetValue(_language, out var dict) && dict.TryGetValue(key, out var value)
                ? value : key;

        /// <summary>供 CoreText 桥接使用：按当前界面语言翻译 Core 层的 key。</summary>
        public string GetForCore(string key) => Get(key);

        public string MissionButton => Get("mission");
        public string OpenMissionTip => Get("openMission");
        public string CloseMissionTip => Get("closeMission");
        public string ConfigTip => Get("configTip");
        public string AboutTip => Get("aboutTip");
        public string MoreTip => Get("moreTip");
        public string RecentTip => Get("ui.recentTip");
        public string MinimizeTip => Get("ui.minimizeTip");
        public string MaximizeTip => Get("ui.maximizeTip");
        public string RestoreTip => Get("ui.restoreTip");
        public string CloseWindowTip => Get("ui.closeWindowTip");
        public string ProviderModelTip => Get("ui.providerModelTip");
        public string AgentModeTip => Get("ui.agentModeTip");
        public string ThinkingTip => Get("ui.thinkingTip");
        public string Exit => Get("exit");
        public string Resume => Get("resume");
        public string DismissRecovery => Get("dismissRecovery");
        public string CompactTip => Get("compactTip");
        public string CompactRule => Get("compactRule");
        public string CompactModel => Get("compactModel");
        public string ThemeLabel => Get("theme");
        public string BackendLabel => Get("backend");
        public string RefreshTreeTip => Get("refreshTree");
        public string ConfigTitle => Get("configTitle");
        public string AboutTitle => Get("aboutTitle");
        public string AboutBody => Get("aboutBody");
        public string SaveButton => Get("save");
        public string CancelButton => Get("cancel");
        public string MissionFiles => Get("files");
        public string AgentLog => Get("log");
        public string EmptyHint => Get("empty");
        public string SelectFileHint => Get("selectFile");
        public string SaveTip => Get("saveTip");
        public string EditTip => Get("edit");
        public string HistoryTip => Get("history");
        public string ClearHistoryTip => Get("clearHistory");
        public string CloseDocTip => Get("closeDoc");
        public string SelectFolder => Get("selectFolder");
        public string AnswerPlaceholder => Get("answer");
        public string SendAnswerTip => Get("sendAnswer");
        public string SessionHistoryTip => Get("sessionHistory");
        public string ArchivedSessionTip => Get("archivedSession");
        public string NewSessionTip => Get("newSession");
        public string ApproveOnceTip => Get("once");
        public string ApproveAlwaysTip => Get("always");
        public string RejectTip => Get("reject");
        public string AutoApprovedText => Get("autoApproved");
        public string InputPlaceholder => Get("input");
        public string SendTip => Get("sendTip");
        public string StopTip => Get("stopTip");
        public string FilesTip => Get("filesTip");
        public string AgentTip => Get("agentTip");
        public string LangTip => Get("langTip");
        public string ConfirmTitle => Get("confirmTitle");
        public string ConfirmBody => Get("confirmBody");
        public string Allow => Get("allow");
        public string Deny => Get("deny");
        public string LogThought => Get("thought");
        public string LogReasoning => Get("reasoning");
        public string LogToolCall => Get("toolCall");
        public string LogToolResult => Get("toolResult");
        public string LogPhase => Get("phase");
        public string LogError => Get("error");
        public string LogDone => Get("done");
        public string LogInfo => Get("info");

        public void SetLanguage(string language)
        {
            Language = language == "zh" || language.StartsWith("zh-", System.StringComparison.OrdinalIgnoreCase)
                ? "zh" : "en";
        }

        public void Toggle() => SetLanguage(_language == "en" ? "zh" : "en");

        private void OnAllChanged()
        {
            foreach (var name in new[]
            {
                nameof(MissionButton), nameof(OpenMissionTip), nameof(CloseMissionTip),
                nameof(ConfigTip), nameof(AboutTip), nameof(MoreTip), nameof(Exit),
                nameof(Resume), nameof(DismissRecovery),
                nameof(CompactTip), nameof(CompactRule), nameof(CompactModel), nameof(ThemeLabel),
                nameof(BackendLabel), nameof(RefreshTreeTip),
                nameof(ConfigTitle), nameof(AboutTitle),
                nameof(AboutBody), nameof(SaveButton), nameof(CancelButton),
                nameof(MissionFiles), nameof(AgentLog), nameof(EmptyHint), nameof(SelectFileHint),
                nameof(SaveTip), nameof(EditTip), nameof(HistoryTip), nameof(ClearHistoryTip),
                nameof(CloseDocTip), nameof(SelectFolder), nameof(AnswerPlaceholder), nameof(SendAnswerTip),
                nameof(SessionHistoryTip), nameof(ArchivedSessionTip), nameof(NewSessionTip),
                nameof(ApproveOnceTip), nameof(ApproveAlwaysTip),
                nameof(RejectTip), nameof(AutoApprovedText),
                nameof(InputPlaceholder), nameof(SendTip), nameof(StopTip),
                nameof(FilesTip), nameof(AgentTip), nameof(LangTip),
                nameof(ConfirmTitle), nameof(ConfirmBody), nameof(Allow), nameof(Deny),
                nameof(LogThought), nameof(LogReasoning), nameof(LogToolCall), nameof(LogToolResult),
                nameof(LogPhase), nameof(LogError), nameof(LogDone), nameof(LogInfo)
            })
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
        }

        public event PropertyChangedEventHandler? PropertyChanged;
    }
}
