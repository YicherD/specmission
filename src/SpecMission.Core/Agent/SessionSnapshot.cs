using System;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace SpecMission.Core.Agent
{
    /// <summary>
    /// 会话快照文件：保存 MAF 会话序列化结果，供持久化/回退使用。
    /// 任务状态已移除——由 AI 在会话中自行管理。
    /// </summary>
    public class SessionSnapshot
    {
        [JsonPropertyName("createdAtUtc")]
        public string CreatedAtUtc { get; set; } = "";

        [JsonPropertyName("label")]
        public string Label { get; set; } = "";

        [JsonPropertyName("session")]
        public JsonElement Session { get; set; }

        /// <summary>快照所在文件（运行时由目录枚举填入，不序列化）。</summary>
        [JsonIgnore]
        public string FilePath { get; set; } = "";

        [JsonIgnore]
        public string Display
        {
            get
            {
                var time = DateTime.TryParse(CreatedAtUtc, out var t) ? t.ToLocalTime().ToString("MM-dd HH:mm:ss") : "";
                return string.IsNullOrEmpty(time) ? Label : time + "  " + Label;
            }
        }

        public static SessionSnapshot? Load(string path)
        {
            try
            {
                var snapshot = JsonSerializer.Deserialize<SessionSnapshot>(File.ReadAllText(path));
                if (snapshot != null)
                {
                    snapshot.FilePath = path;
                    // 防御性 Clone：JsonElement 依附于反序列化时的临时 JsonDocument，
                    // Clone 成独立副本，避免快照在后续传递/再序列化时受文档生命周期影响。
                    if (snapshot.Session.ValueKind != JsonValueKind.Undefined)
                        snapshot.Session = snapshot.Session.Clone();
                }
                return snapshot;
            }
            catch
            {
                return null;
            }
        }
    }
}
