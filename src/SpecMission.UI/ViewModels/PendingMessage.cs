using System;

namespace SpecMission.UI.ViewModels
{
    /// <summary>上一轮运行中收到的新消息：排队等待，或标为 steer 优先发送。</summary>
    public class PendingMessage
    {
        public string Text { get; }
        public bool IsSteer { get; set; }
        public string QueuedAtUtc { get; }

        public PendingMessage(string text, bool isSteer = false, string? queuedAtUtc = null)
        {
            Text = text;
            IsSteer = isSteer;
            QueuedAtUtc = queuedAtUtc ?? DateTime.UtcNow.ToString("o");
        }
    }
}
