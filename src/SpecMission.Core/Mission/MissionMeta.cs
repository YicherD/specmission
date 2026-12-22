using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace SpecMission.Core.Mission
{
    public class MissionMeta
    {
        public string Id { get; set; } = "";
        /// <summary>任务名称；新任务统一使用完整 Id（不再单独生成可读名）。</summary>
        public string Name { get; set; } = "";
        public string CreatedAtUtc { get; set; } = "";
        public string UpdatedAtUtc { get; set; } = "";
        public MissionStatus Status { get; set; } = MissionStatus.Draft;
        public int SpecVersion { get; set; } = 1;

        /// <summary>用户选择的工作区根目录（任务文件实际存放位置）。</summary>
        public string RootPath { get; set; } = "";

        /// <summary>已创建会话数（1~9999），新会话按时间顺序 +1。</summary>
        public int SessionCounter { get; set; } = 0;

        /// <summary>当前会话 id，如 s-0001；一个 mission 同时只有一个会话。</summary>
        public string CurrentSessionId { get; set; } = "";

        /// <summary>该任务的最近文档列表（按路径去重、最近优先，最多 20），不再放在全局配置里。</summary>
        public List<string> RecentFiles { get; set; } = new List<string>();

        /// <summary>从「最近任务」菜单中隐藏（仅隐藏显示，任务文件本身保留）。</summary>
        public bool HiddenFromRecent { get; set; } = false;
    }

    public enum MissionStatus
    {
        Draft,            // 只有 spec.md
        Planning,         // agent 在出方案
        PlanConfirmed,    // 用户确认了方案
        Executing,        // agent 在执行（逐任务写入 process.md）
        Paused,           // 用户暂停
        Reported,         // agent 出了验收报告
        Done,             // 用户验收通过
        Failed            // 执行失败
    }
}
