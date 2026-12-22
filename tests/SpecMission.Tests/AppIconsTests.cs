using SpecMission.UI.Icons;
using System.Collections.Generic;
using System.Reflection;
using Xunit;

namespace SpecMission.Tests
{
    public class AppIconsTests
    {
        [Fact]
        public void EveryActionHasADistinctIconPath()
        {
            // 全局约束：不同操作不共用图标路径，避免"新建任务=新建文件夹""关闭任务=关闭窗口"这类混淆。
            var fields = typeof(AppIcons).GetFields(BindingFlags.Public | BindingFlags.Static);
            var data = System.Array.FindAll(fields, f => f.FieldType == typeof(string) && f.Name.EndsWith("Data"));
            Assert.True(data.Length >= 29);
            var seen = new Dictionary<string, string>();
            foreach (var f in data)
            {
                var value = (string)f.GetValue(null)!;
                Assert.StartsWith("M", value);
                Assert.False(seen.TryGetValue(value, out var other),
                    $"{f.Name} shares the same path with {other}");
                seen[value] = f.Name;
            }
            // 纯横线会让 Stretch=Uniform 的包围盒高度为 0；最小化必须是带高度的细长矩形。
            Assert.Contains("v2H", AppIcons.WindowMinimizeData);
        }

        [Theory]
        [InlineData("src", true, "Folder")]
        [InlineData("a.cs", false, "FileCode")]
        [InlineData("a.py", false, "FileCode")]
        [InlineData("README.md", false, "FileMarkdown")]
        [InlineData("MainWindow.axaml", false, "FileXaml")]
        [InlineData("shot.png", false, "FileImage")]
        [InlineData("config.json", false, "FileConfig")]
        [InlineData("notes.txt", false, "FileText")]
        [InlineData("unknown.bin", false, "File")]
        public void FileTreeIconsDifferByType(string name, bool isDirectory, string expected)
            => Assert.Equal(expected, AppIcons.ForFileKey(name, isDirectory));
    }
}
