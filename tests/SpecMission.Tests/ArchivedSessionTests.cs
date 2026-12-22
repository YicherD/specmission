using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using SpecMission.Core.Agent;
using Xunit;

namespace SpecMission.Tests
{
    public class ArchivedSessionTests
    {
        [Fact]
        public void LoadsArchiveWithNullSessionAndTranscript()
        {
            var dir = Path.Combine(Path.GetTempPath(), "sm-archive-test-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            var file = Path.Combine(dir, "s-0007.json");
            try
            {
                File.WriteAllText(file,
                    "{\"createdAtUtc\":\"2026-12-20T10:00:00Z\",\"label\":\"session s-0007\"," +
                    "\"session\":null,\"transcript\":[\"You: hello\",\"AI: hi there\"]}");

                var archived = ArchivedSession.Load(file);
                Assert.NotNull(archived);
                Assert.Equal("s-0007", archived!.Id);
                Assert.Equal(2, archived.Transcript.Count);
                Assert.Equal("AI: hi there", archived.Transcript.Last());
                Assert.Equal(JsonValueKind.Null, archived.Session.ValueKind);
                Assert.Contains("s-0007", archived.Display);
                Assert.Contains("hello", archived.Display); // 摘要取首句
            }
            finally { Directory.Delete(dir, recursive: true); }
        }

        [Fact]
        public void ListAllOrdersByIdDescending()
        {
            var dir = Path.Combine(Path.GetTempPath(), "sm-archive-list-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try
            {
                foreach (var id in new[] { "s-0001", "s-0003", "s-0002" })
                    File.WriteAllText(Path.Combine(dir, id + ".json"),
                        "{\"label\":\"\",\"session\":null,\"transcript\":[]}");

                var list = ArchivedSession.ListAll(dir);
                Assert.Equal(new[] { "s-0003", "s-0002", "s-0001" }, list.Select(x => x.Id));
            }
            finally { Directory.Delete(dir, recursive: true); }
        }
    }
}
