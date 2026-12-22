using System;
using System.IO;
using System.Linq;
using SpecMission.Core.Mission;
using Xunit;

namespace SpecMission.Tests
{
    public class MissionInboxTests
    {
        [Fact]
        public void RoundTrip_PreservesTextSteerAndTimestamp()
        {
            var dir = Path.Combine(Path.GetTempPath(), "sm-inbox-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            var file = Path.Combine(dir, "inbox.json");
            try
            {
                var items = new[]
                {
                    new QueuedMessage { Text = "普通消息", IsSteer = false, QueuedAtUtc = "2026-12-20T10:00:00Z" },
                    new QueuedMessage { Text = "优先消息", IsSteer = true, QueuedAtUtc = "2026-12-20T10:01:00Z" }
                };
                MissionInbox.Save(file, items);
                Assert.True(File.Exists(file));

                var loaded = MissionInbox.Load(file);
                Assert.Equal(2, loaded.Count);
                Assert.Equal("普通消息", loaded[0].Text);
                Assert.False(loaded[0].IsSteer);
                Assert.Equal("2026-12-20T10:00:00Z", loaded[0].QueuedAtUtc);
                Assert.True(loaded[1].IsSteer);
            }
            finally { Directory.Delete(dir, recursive: true); }
        }

        [Fact]
        public void CorruptedFile_ReturnsEmpty_AndSaveOverwrites()
        {
            var dir = Path.Combine(Path.GetTempPath(), "sm-inbox-bad-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            var file = Path.Combine(dir, "inbox.json");
            try
            {
                File.WriteAllText(file, "{ not json ]");
                Assert.Empty(MissionInbox.Load(file));

                MissionInbox.Save(file, new[] { new QueuedMessage { Text = "恢复后第一条" } });
                Assert.Single(MissionInbox.Load(file));
            }
            finally { Directory.Delete(dir, recursive: true); }
        }
    }
}
