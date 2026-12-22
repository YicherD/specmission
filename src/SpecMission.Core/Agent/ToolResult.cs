using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace SpecMission.Core.Agent
{
    /// <summary>
    /// 工具调用结果。agent 每调一次工具会拿到一个 ToolResult。
    /// </summary>
    public class ToolResult
    {
        public string Name { get; set; } = "";
        public bool Success { get; set; } = true;
        public string Output { get; set; } = "";
        public string? Error { get; set; }

        public static ToolResult Ok(string name, string output) =>
            new ToolResult { Name = name, Success = true, Output = output };

        public static ToolResult Fail(string name, string error) =>
            new ToolResult { Name = name, Success = false, Error = error };
    }

    /// <summary>
    /// 用户提问回调。agent 需要用户输入/选择时触发，UI 在会话区内联展示问题、
    /// 选择按钮与回答输入框，不弹模态框。choices 用 | 分隔；返回用户的选择或输入文本。
    /// </summary>
    public delegate Task<string> AskUserCallback(string question, string choices);
}
