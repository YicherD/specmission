using System;
using System.Collections.Generic;

namespace SpecMission.Core.Mission
{
    /// <summary>
    /// Mission 路径约定：
    /// - 任务文件（spec/plan/process/report/artifacts/state）在用户选择的工作区根目录 Dir；
    /// - meta.json 仍保留在 ~/.specmission/missions/&lt;id&gt;/，仅占极小空间。
    /// </summary>
    public class MissionPaths
    {
        public string Root { get; }
        public string Id { get; }
        public string Dir { get; }

        public MissionPaths(string root, string id, string workspaceRoot)
        {
            Root = root;
            Id = id;
            Dir = System.IO.Path.GetFullPath(workspaceRoot);
        }

        public string MetaDir => System.IO.Path.Combine(Root, "missions", Id);
        public string MetaFile => System.IO.Path.Combine(MetaDir, "meta.json");
        public string StateFile => System.IO.Path.Combine(MetaDir, "state.json");
        /// <summary>排队消息（inbox.json）：运行中入队的消息，重启后恢复。</summary>
        public string InboxFile => System.IO.Path.Combine(MetaDir, "inbox.json");
        /// <summary>会话快照放 mission 元数据目录，与 meta.json 同处 ~/.specmission/missions/&lt;id&gt;/。</summary>
        public string SessionsDir => System.IO.Path.Combine(MetaDir, "sessions");
        /// <summary>归档会话（s-0001.json ...）与快照分开存放，避免混入回退历史。</summary>
        public string SessionArchiveDir => System.IO.Path.Combine(SessionsDir, "archive");
    }
}
