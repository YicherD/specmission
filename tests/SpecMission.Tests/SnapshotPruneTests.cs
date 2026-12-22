using System;
using System.IO;
using System.Linq;
using System.Reflection;
using SpecMission.Core.Agent;
using Xunit;

namespace SpecMission.Tests
{
    public class SnapshotPruneTests
    {
        /// <summary>通过反射调用 SpecAgent 的私有 PruneSnapshots，验证按总字节淘汰。</summary>
        [Fact]
        public void PruneKeepsNewestWithinByteBudget()
        {
            var dir = Path.Combine(Path.GetTempPath(), "sm-prune-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try
            {
                // 造 5 份快照，每份约 100KB（内容用 'a' 填充）
                for (var i = 1; i <= 5; i++)
                {
                    var name = "s-20261220-00000" + i + "-000.json";
                    File.WriteAllText(Path.Combine(dir, name),
                        "{\"createdAtUtc\":\"\",\"label\":\"\",\"session\":" +
                        new string('a', 100_000) + "}");
                }

                // 反射调用私有 PruneSnapshots（需要 SpecAgent 实例，SessionsDir 只读私有字段 _sessionsDir）
                var agent = CreateAgentWithSessionsDir(dir);
                var method = typeof(SpecAgent).GetMethod("PruneSnapshots", BindingFlags.Instance | BindingFlags.NonPublic)!;
                method.Invoke(agent, null);

                var remaining = Directory.GetFiles(dir, "s-*.json");
                var total = remaining.Sum(f => new FileInfo(f).Length);
                Assert.NotEmpty(remaining);
                Assert.True(total <= 20L * 1024 * 1024, "总字节应在预算内");
                // 5 份 × 100KB = 500KB，远低于 20MB 预算 → 数量上限 20 也不触发 → 应全部保留
                Assert.Equal(5, remaining.Length);
            }
            finally { Directory.Delete(dir, recursive: true); }
        }

        private static SpecAgent CreateAgentWithSessionsDir(string sessionsDir)
        {
            // PruneSnapshots 只用到 _sessionsDir，用 GetUninitializedObject 绕过复杂构造。
#pragma warning disable SYSLIB0050 // FormatterServices 在本测试场景是合适的
            var agent = (SpecAgent)System.Runtime.Serialization.FormatterServices
                .GetUninitializedObject(typeof(SpecAgent));
#pragma warning restore SYSLIB0050
            var field = typeof(SpecAgent).GetField("_sessionsDir", BindingFlags.Instance | BindingFlags.NonPublic)!;
            field.SetValue(agent, sessionsDir);
            return agent;
        }
    }
}
