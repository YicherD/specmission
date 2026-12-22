using System;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace SpecMission.Core.Agent
{
    /// <summary>
    /// 运行中断标记（持久化到 state.json）。
    /// 正常结束/用户中断清除，异常退出保留供 UI 提示"上次运行被中断"。
    /// 阶段/任务编排已移除——文件与任务进度全部由 AI 自行在会话中管理。
    /// </summary>
    public class AgentState
    {
        /// <summary>执行中的预写标记（UTC 时间）；正常结束/用户中断清除，异常退出保留供恢复提示。</summary>
        [JsonPropertyName("execution_claim")]
        public string? ExecutionClaim { get; set; }

        public AgentState Clone()
            => JsonSerializer.Deserialize<AgentState>(JsonSerializer.Serialize(this))!;
    }
}
