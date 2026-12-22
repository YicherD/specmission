using System;
using System.Text;
using SpecMission.Core.State;

namespace SpecMission.Core.Agent
{
    /// <summary>
    /// 循环保护：在高置信度信号上检测"模型绕圈"，不猜语义。
    /// - 工具：连续 N 次完全相同（工具名+参数+描述）的工具调用；轮询类工具豁免。
    /// - 文本：最近输出窗口里，末尾 160 个归一化字符逐字重复 N 次。
    /// 两者都是"精确重复"，代码/表格等合理重复几乎不会误报；不使用模糊相似度。
    /// </summary>
    public sealed class LoopGuard
    {
        private const int WindowMax = 4000;
        private const int TailLen = 160;
        // 状态查询/轮询类工具重复调用通常是合理的，不计入循环判定。
        private static readonly string[] PollingTools =
        {
            "wait_background", "todos_get_remaining", "todos_get_all", "file_access_ls"
        };

        private readonly bool _enabled;
        private readonly int _toolRepeat;
        private readonly int _textRepeat;
        private readonly StringBuilder _textWindow = new();
        private string _lastToolSig = "";
        private int _toolStreak;
        private bool _triggered;

        public LoopGuard(bool enabled, int toolRepeat, int textRepeat)
        {
            _enabled = enabled;
            _toolRepeat = Math.Max(2, toolRepeat);
            _textRepeat = Math.Max(2, textRepeat);
        }

        /// <summary>每轮运行开始前调用，清空上一轮的累计状态。</summary>
        public void Reset()
        {
            _textWindow.Clear();
            _lastToolSig = "";
            _toolStreak = 0;
            _triggered = false;
        }

        /// <summary>观察一条事件；检测到循环时返回原因（同一轮只触发一次）。</summary>
        public string? Observe(AgentEvent ev)
        {
            if (!_enabled || _triggered || ev == null) return null;
            if (ev.Type == AgentEventType.ToolCall)
            {
                var sig = Signature(ev);
                if (sig == _lastToolSig) _toolStreak++;
                else { _lastToolSig = sig; _toolStreak = 1; }
                if (_toolStreak < _toolRepeat || IsPolling(ev.Tool)) return null;
                _triggered = true;
                return CoreText.T("core.loopToolRepeat", _toolStreak, ev.Tool, Trim(ev.Args, 120));
            }
            if (ev.Type != AgentEventType.Thought && ev.Type != AgentEventType.Reasoning) return null;

            var text = Normalize(ev.Text);
            if (text.Length == 0) return null;
            _textWindow.Append(text);
            if (_textWindow.Length > WindowMax)
                _textWindow.Remove(0, _textWindow.Length - WindowMax);
            if (_textWindow.Length < TailLen * 2) return null;

            var all = _textWindow.ToString();
            var tail = all.Substring(all.Length - TailLen, TailLen);
            var count = Count(all, tail);
            if (count < _textRepeat) return null;
            _triggered = true;
            return CoreText.T("core.loopTextRepeat", count);
        }

        private static string Signature(AgentEvent ev)
        {
            // ACP 工具调用只给 title（在 Text 里），Builtin 给 Tool/Args。
            var raw = (ev.Tool ?? "") + "|" + (ev.Args ?? "") + "|" + (ev.Text ?? "");
            return Trim(raw, 300);
        }

        private static bool IsPolling(string? tool)
        {
            if (string.IsNullOrEmpty(tool)) return false;
            foreach (var p in PollingTools)
                if (tool.Contains(p, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        private static string Normalize(string? s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            var sb = new StringBuilder(s.Length);
            foreach (var c in s)
            {
                if (!char.IsWhiteSpace(c)) sb.Append(c);
            }
            return sb.ToString();
        }

        private static int Count(string source, string pattern)
        {
            var count = 0;
            var start = 0;
            while (start <= source.Length - pattern.Length)
            {
                var idx = source.IndexOf(pattern, start, StringComparison.Ordinal);
                if (idx < 0) break;
                count++;
                start = idx + pattern.Length; // 非重叠计数
            }
            return count;
        }

        private static string Trim(string? s, int max)
        {
            if (string.IsNullOrEmpty(s)) return "";
            s = s.Replace('\r', ' ').Replace('\n', ' ');
            return s.Length <= max ? s : s.Substring(0, max) + "…";
        }
    }
}
