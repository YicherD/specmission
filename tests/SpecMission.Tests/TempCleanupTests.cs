using System;
using System.IO;
using SpecMission.Core.State;
using Xunit;

namespace SpecMission.Tests
{
    public class TempCleanupTests
    {
        [Fact]
        public void RemovesOnlyStaleBundles()
        {
            // 用独立临时根模拟 %TEMP%\.net\<app>，避免碰真实目录。
            var root = Path.Combine(Path.GetTempPath(), "sm-cleanup-test-" + Guid.NewGuid().ToString("N"));
            var app = "TestApp";
            var appDir = Path.Combine(root, ".net", app);
            Directory.CreateDirectory(appDir);
            try
            {
                var fresh = Path.Combine(appDir, "fresh");
                var stale = Path.Combine(appDir, "stale");
                Directory.CreateDirectory(fresh);
                Directory.CreateDirectory(stale);
                File.WriteAllText(Path.Combine(stale, "lib.dll"), "x");

                // 把 stale 的写入时间调到 3 天前
                Directory.SetLastWriteTimeUtc(stale, DateTime.UtcNow.AddDays(-3));

                var removed = TempCleanup.CleanupOldBundles(app, TimeSpan.FromHours(2), root);

                Assert.Equal(1, removed);
                Assert.True(Directory.Exists(fresh));
                Assert.False(Directory.Exists(stale));
            }
            finally { Directory.Delete(root, recursive: true); }
        }
    }
}
