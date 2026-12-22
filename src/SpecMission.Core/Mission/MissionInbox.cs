using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using SpecMission.Core.State;

namespace SpecMission.Core.Mission
{
    /// <summary>排队消息 DTO（Core 层，不依赖 UI）。</summary>
    public class QueuedMessage
    {
        [JsonPropertyName("text")]
        public string Text { get; set; } = "";

        [JsonPropertyName("steer")]
        public bool IsSteer { get; set; }

        [JsonPropertyName("queuedAtUtc")]
        public string QueuedAtUtc { get; set; } = "";
    }

    /// <summary>
    /// mission 的排队消息（inbox.json）：运行中用户发的消息先入队，重启/崩溃后不丢。
    /// 每个 mission 一份，存于元数据目录（与工作区隔离，AI 看不到）。原子写，避免半截文件。
    /// </summary>
    public static class MissionInbox
    {
        private static readonly JsonSerializerOptions Opts = new()
        {
            WriteIndented = true,
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase
        };

        public static List<QueuedMessage> Load(string path)
        {
            try
            {
                if (!File.Exists(path)) return new List<QueuedMessage>();
                var items = JsonSerializer.Deserialize<List<QueuedMessage>>(File.ReadAllText(path), Opts);
                return items?.Where(x => !string.IsNullOrWhiteSpace(x.Text)).ToList() ?? new List<QueuedMessage>();
            }
            catch { return new List<QueuedMessage>(); }
        }

        public static void Save(string path, IEnumerable<QueuedMessage> items)
        {
            try
            {
                var dir = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                var tmp = path + ".tmp";
                File.WriteAllText(tmp, JsonSerializer.Serialize(items.ToList(), Opts), new UTF8Encoding(false));
                File.Move(tmp, path, overwrite: true);
            }
            catch (Exception ex)
            {
                // 写盘失败不能影响 UI 主流程，只记日志。
                AppLog.Write("inbox save failed: " + ex.Message);
            }
        }
    }
}
