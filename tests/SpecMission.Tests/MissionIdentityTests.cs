using System;
using System.IO;
using SpecMission.Core.Mission;
using Xunit;

namespace SpecMission.Tests
{
    public class MissionIdentityTests
    {
        [Fact]
        public void FindByRoot_ReusesSameMissionForSameDirectory()
        {
            var root = Path.Combine(Path.GetTempPath(), "sm-mission-root-" + Guid.NewGuid().ToString("N"));
            var store = Path.Combine(root, "store");
            var work = Path.Combine(root, "workdir");
            Directory.CreateDirectory(work);
            try
            {
                var mgr = new MissionManager(store);
                var created = mgr.Create("", work);

                // 完全一致
                Assert.Equal(created.Id, mgr.FindByRoot(work)?.Id);
                // 尾随分隔符
                Assert.Equal(created.Id, mgr.FindByRoot(work + Path.DirectorySeparatorChar)?.Id);
                // 大小写差异（Windows 不敏感，Linux 上 GetFullPath 不归一大小写，此断言仅 Windows 有效）
                if (OperatingSystem.IsWindows())
                    Assert.Equal(created.Id, mgr.FindByRoot(work.ToUpperInvariant())?.Id);

                // 不同目录 → null
                var other = Path.Combine(root, "other");
                Directory.CreateDirectory(other);
                Assert.Null(mgr.FindByRoot(other));
            }
            finally { Directory.Delete(root, recursive: true); }
        }

        [Fact]
        public void CreateDoesNotGenerateTemplateFiles()
        {
            var root = Path.Combine(Path.GetTempPath(), "sm-mission-tpl-" + Guid.NewGuid().ToString("N"));
            var store = Path.Combine(root, "store");
            var work = Path.Combine(root, "work");
            Directory.CreateDirectory(work);
            try
            {
                var mgr = new MissionManager(store);
                mgr.Create("", work);
                // 工作目录不应被程序写入任何模板文件
                Assert.Empty(Directory.EnumerateFileSystemEntries(work));
                // meta 只在 store
                Assert.True(File.Exists(Path.Combine(store, "missions", mgr.FindByRoot(work)!.Id, "meta.json")));
            }
            finally { Directory.Delete(root, recursive: true); }
        }

        [Fact]
        public void RecentFiles_AreStoredPerMission()
        {
            var root = Path.Combine(Path.GetTempPath(), "sm-mission-recent-" + Guid.NewGuid().ToString("N"));
            var store = Path.Combine(root, "store");
            var w1 = Path.Combine(root, "w1");
            var w2 = Path.Combine(root, "w2");
            Directory.CreateDirectory(w1);
            Directory.CreateDirectory(w2);
            try
            {
                var mgr = new MissionManager(store);
                var a = mgr.Create("", w1);
                var b = mgr.Create("", w2);

                mgr.SetRecentFiles(a.Id, new[] { "/shared/a.md", "/only-a.md" });
                mgr.SetRecentFiles(b.Id, new[] { "/shared/b.md" });

                Assert.Equal(new[] { "/shared/a.md", "/only-a.md" }, mgr.GetRecentFiles(a.Id));
                Assert.Equal(new[] { "/shared/b.md" }, mgr.GetRecentFiles(b.Id));
                Assert.Empty(mgr.GetRecentFiles("m-nonexistent"));
            }
            finally { Directory.Delete(root, recursive: true); }
        }

        [Fact]
        public void GetRecent_OrdersByLastAccess()
        {
            var root = Path.Combine(Path.GetTempPath(), "sm-mission-order-" + Guid.NewGuid().ToString("N"));
            var store = Path.Combine(root, "store");
            var w1 = Path.Combine(root, "w1");
            var w2 = Path.Combine(root, "w2");
            Directory.CreateDirectory(w1);
            Directory.CreateDirectory(w2);
            try
            {
                var mgr = new MissionManager(store);
                var a = mgr.Create("", w1);
                var b = mgr.Create("", w2);

                // 模拟再次访问 a：写回最近文档会刷新 UpdatedAtUtc
                mgr.SetRecentFiles(a.Id, new[] { "/a.md" });
                var recent = mgr.GetRecent(5);
                Assert.Equal(a.Id, recent[0].Id);
                Assert.Equal(b.Id, recent[1].Id);
            }
            finally { Directory.Delete(root, recursive: true); }
        }

        [Fact]
        public void HiddenMissionIsExcludedFromRecentButNotDeleted()
        {
            var root = Path.Combine(Path.GetTempPath(), "sm-mission-hidden-" + Guid.NewGuid().ToString("N"));
            var store = Path.Combine(root, "store");
            var w1 = Path.Combine(root, "w1");
            var w2 = Path.Combine(root, "w2");
            Directory.CreateDirectory(w1);
            Directory.CreateDirectory(w2);
            try
            {
                var mgr = new MissionManager(store);
                var a = mgr.Create("", w1);
                mgr.Create("", w2);

                mgr.SetRecentVisibility(a.Id, false);
                var recent = mgr.GetRecent(5);
                Assert.DoesNotContain(recent, m => m.Id == a.Id);
                Assert.Single(recent); // 两个任务隐藏一个后只剩一个
                // 任务文件仍在，只是从最近列表隐藏
                Assert.True(File.Exists(Path.Combine(store, "missions", a.Id, "meta.json")));

                mgr.SetRecentVisibility(a.Id, true);
                Assert.Contains(mgr.GetRecent(5), m => m.Id == a.Id);
            }
            finally { Directory.Delete(root, recursive: true); }
        }
    }
}
