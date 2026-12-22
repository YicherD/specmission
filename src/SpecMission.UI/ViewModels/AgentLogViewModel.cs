using System;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;
using SpecMission.UI.Localization;

namespace SpecMission.UI.ViewModels
{
    /// <summary>Agent 日志条目。同一 StreamId 的流式片段合并到一条，逐块更新。</summary>
    public class AgentLogEntry : INotifyPropertyChanged
    {
        public event PropertyChangedEventHandler? PropertyChanged;

        public Core.Agent.AgentEventType Type { get; }
        public string StreamId { get; }
        public string Tool { get; }
        public string Args { get; }
        public DateTime Timestamp { get; }

        private bool _isExpanded = false;
        public bool IsExpanded
        {
            get => _isExpanded;
            set
            {
                if (_isExpanded == value) return;
                _isExpanded = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsExpanded)));
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(ToggleGlyph)));
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(ShowBody)));
            }
        }

        public string ToggleGlyph => _isExpanded ? UiGlyphs.Expanded : UiGlyphs.Collapsed;

        /// <summary>工具调用/结果/错误、推理显示可折叠触发行；用户输入与 AI 正文没有折叠按钮。</summary>
        public bool CanCollapse => Type is Core.Agent.AgentEventType.ToolCall
            or Core.Agent.AgentEventType.ToolResult
            or Core.Agent.AgentEventType.Error
            or Core.Agent.AgentEventType.Reasoning;

        /// <summary>用户输入与 AI 正文没有折叠按钮，正文始终可见；工具卡片与推理受 IsExpanded 控制。</summary>
        public bool ShowBody => !CanCollapse || IsExpanded;

        private string _text;
        public string Text
        {
            get => _text;
            private set
            {
                if (_text == value) return;
                _text = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Text)));
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(DisplayText)));
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Markdown)));
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IconLabel)));
            }
        }

        public AgentLogEntry(Core.Agent.AgentEvent e, bool reasoningCollapsed = true)
        {
            Type = e.Type;
            StreamId = e.StreamId;
            Tool = e.Tool;
            Args = e.Args;
            _text = e.Text;
            Timestamp = DateTime.Now;
            // 工具卡片默认收起；推理按配置决定初始状态；其余类型没有折叠按钮。
            _isExpanded = Type == Core.Agent.AgentEventType.Reasoning ? !reasoningCollapsed : false;
        }

        public void AppendText(string more) => Text += more;

        public void RaiseLabelChanged()
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Label)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IconLabel)));
        }

        private bool IsUserNote => Type == Core.Agent.AgentEventType.Thought && _text.StartsWith("You: ", StringComparison.Ordinal);

        /// <summary>类 Zed 的紧凑标签：小图标 + 事件/工具名。工具调用直接显示真实工具名。</summary>
        public string IconLabel
        {
            get
            {
                var icon = Type switch
                {
                    Core.Agent.AgentEventType.Thought => IsUserNote ? "💬" : "💭",
                    Core.Agent.AgentEventType.Reasoning => "⚙",
                    Core.Agent.AgentEventType.ToolCall => ToolIcon(Tool),
                    Core.Agent.AgentEventType.ToolResult => "▸",
                    Core.Agent.AgentEventType.Error => "❌",
                    Core.Agent.AgentEventType.Done => "✅",
                    _ => "•"
                };
                if (Type == Core.Agent.AgentEventType.ToolCall) return icon + " " + Tool;
                if (IsUserNote) return icon + " You";
                return icon + " " + Label;
            }
        }

        /// <summary>正文不需要重复标签，其余事件显示紧凑的图标+标签行。</summary>
        public bool ShowLabel => !(Type == Core.Agent.AgentEventType.Thought && !IsUserNote);

        /// <summary>用户消息、工具结果与错误用卡片；正文/推理/工具调用保持紧凑行。</summary>
        public bool IsCard => IsUserNote
            || Type == Core.Agent.AgentEventType.ToolResult
            || Type == Core.Agent.AgentEventType.Error
            || Type == Core.Agent.AgentEventType.Done;

        /// <summary>交给 StreamMark 渲染的 markdown 片段；diff 行用 diff 代码块高亮。</summary>
        public string Markdown
        {
            get
            {
                if (Type == Core.Agent.AgentEventType.ToolCall)
                    return string.IsNullOrWhiteSpace(Args) ? "" : "`" + Args + "`";
                if (Type == Core.Agent.AgentEventType.ToolResult && HasDiffLines(Text))
                    return "```diff\n" + Text + "\n```";
                if (IsUserNote)
                {
                    var body = _text.StartsWith("You: ", StringComparison.Ordinal) ? _text.Substring(5) : _text;
                    return string.Join("\n", body.Split('\n').Select(line => "> " + line));
                }
                if (Type == Core.Agent.AgentEventType.Reasoning)
                    return string.Join("\n", _text.Split('\n').Select(line => "> " + line));
                return _text;
            }
        }

        private static bool HasDiffLines(string text)
        {
            var lines = text.Split('\n');
            return lines.Any(l => l.StartsWith("+", StringComparison.Ordinal)
                               || l.StartsWith("-", StringComparison.Ordinal));
        }

        private static string ToolIcon(string tool) => tool.ToLowerInvariant() switch
        {
            "read" or "read_file" or "grep" or "search_files" => "⌕",
            "edit" or "write_file" => "≡",
            "list_dir" => "📁",
            "run_command" => "⌘",
            _ => "◆"
        };

        /// <summary>工具调用显示名称与参数；模型正文/推理用 Markdown 引用格式显示。</summary>
        public string DisplayText
        {
            get
            {
                var raw = Type == Core.Agent.AgentEventType.ToolCall
                    ? (Tool + " " + Args)
                    : Text;
                if (Type == Core.Agent.AgentEventType.Thought || Type == Core.Agent.AgentEventType.Reasoning)
                    return string.Join("\n", raw.Split('\n').Select(line => "> " + line));
                return raw;
            }
        }

        public string Label
        {
            get
            {
                var l = UiText.Instance;
                return Type switch
                {
                    Core.Agent.AgentEventType.Thought => l.LogThought,
                    Core.Agent.AgentEventType.Reasoning => l.LogReasoning,
                    Core.Agent.AgentEventType.ToolCall => l.LogToolCall,
                    Core.Agent.AgentEventType.ToolResult => l.LogToolResult,
                    Core.Agent.AgentEventType.Error => l.LogError,
                    Core.Agent.AgentEventType.Done => l.LogDone,
                    _ => l.LogInfo
                };
            }
        }
    }

    public class AgentLogViewModel
    {
        public ObservableCollection<AgentLogEntry> Entries { get; } = new ObservableCollection<AgentLogEntry>();
        public event Action<string>? EntryAdded;

        /// <summary>新推理条目的初始折叠状态（来自 ui.reasoningCollapsed）。</summary>
        public bool ReasoningCollapsed { get; set; } = true;

        public void Append(Core.Agent.AgentEvent e)
        {
            if (!string.IsNullOrEmpty(e.StreamId) && Entries.Count > 0)
            {
                var last = Entries[Entries.Count - 1];
                if (last.StreamId == e.StreamId && last.Type == e.Type)
                {
                    last.AppendText(e.Text);
                    return;
                }
            }

            var entry = new AgentLogEntry(e, ReasoningCollapsed);
            // 上限防止长时间运行时日志无限增长拖垮 UI。
            while (Entries.Count >= 600) Entries.RemoveAt(0);
            Entries.Add(entry);
            EntryAdded?.Invoke(FormatEntry(entry));
        }

        public void Clear() => Entries.Clear();

        public void RefreshLabels()
        {
            foreach (var entry in Entries) entry.RaiseLabelChanged();
        }

        public static string FormatEntry(AgentLogEntry e)
        {
            var icon = e.Type switch
            {
                Core.Agent.AgentEventType.Thought => "💭",
                Core.Agent.AgentEventType.Reasoning => "🧠",
                Core.Agent.AgentEventType.ToolCall => "🔧",
                Core.Agent.AgentEventType.ToolResult => "📄",
                Core.Agent.AgentEventType.Error => "❌",
                Core.Agent.AgentEventType.Done => "✅",
                _ => "•"
            };
            return icon + " " + e.Text + (e.Args.Length > 0 ? " (" + e.Args + ")" : "");
        }
    }
}
