using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace SpecMission.Core.Agent
{
    /// <summary>
    /// 归档会话（sessions/archive/s-NNNN.json）：保留完整对话供日后切换回来继续。
    /// 由 NewSessionAsync 在开启新会话前写入；与回退快照（同一会话的时间点）语义不同。
    /// </summary>
    public class ArchivedSession
    {
        public string Id { get; set; } = "";          // 文件名 s-NNNN
        public string CreatedAtUtc { get; set; } = "";
        public string Label { get; set; } = "";
        public JsonElement Session { get; set; }     // MAF 会话序列化
        public List<string> Transcript { get; set; } = new(); // UI 可见对话记录（ACP 后端也完整）
        public string FilePath { get; set; } = "";

        [JsonIgnore]
        public string Display
        {
            get
            {
                var time = DateTime.TryParse(CreatedAtUtc, out var t)
                    ? t.ToLocalTime().ToString("MM-dd HH:mm") : "";
                var preview = Transcript.FirstOrDefault(s => !string.IsNullOrWhiteSpace(s)) ?? Label;
                if (preview.Length > 40) preview = preview.Substring(0, 40) + "…";
                return string.IsNullOrEmpty(time) ? Id + "  " + preview : Id + " · " + time + "  " + preview;
            }
        }

        /// <summary>列出归档目录里的全部会话（按 id 倒序）。</summary>
        public static List<ArchivedSession> ListAll(string archiveDir)
        {
            if (!Directory.Exists(archiveDir)) return new List<ArchivedSession>();
            return Directory.EnumerateFiles(archiveDir, "s-*.json")
                .Select(Load)
                .Where(x => x != null)
                .Cast<ArchivedSession>()
                .OrderByDescending(x => x.Id)
                .ToList();
        }

        public static ArchivedSession? Load(string path)
        {
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(path));
                var root = doc.RootElement;
                var item = new ArchivedSession
                {
                    Id = Path.GetFileNameWithoutExtension(path),
                    FilePath = path,
                    CreatedAtUtc = root.TryGetProperty("createdAtUtc", out var c) ? c.GetString() ?? "" : "",
                    Label = root.TryGetProperty("label", out var l) ? l.GetString() ?? "" : "",
                    Transcript = root.TryGetProperty("transcript", out var t) && t.ValueKind == JsonValueKind.Array
                        ? t.EnumerateArray().Select(x => x.GetString() ?? "").ToList()
                        : new List<string>()
                };
                if (root.TryGetProperty("session", out var s) && s.ValueKind != JsonValueKind.Undefined)
                    item.Session = s.Clone(); // 脱离 JsonDocument 生命周期
                return item;
            }
            catch { return null; }
        }
    }
}
