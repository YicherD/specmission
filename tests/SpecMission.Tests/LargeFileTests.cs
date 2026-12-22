using System;
using System.IO;
using SpecMission.Core.State;
using SpecMission.UI.ViewModels;
using Xunit;

namespace SpecMission.Tests
{
    /// <summary>
    /// 大文件保护测试：阈值 2 MiB = 2,097,152 字节，边界精确到 1 byte。
    /// 文件用纯 ASCII 'a' 写入，字节数 == 字符数，可精确控制。
    /// </summary>
    public class LargeFileTests
    {
        private static string MakeAsciiFile(long byteCount)
        {
            var path = Path.Combine(Path.GetTempPath(), "sm-size-" + Guid.NewGuid().ToString("N") + ".txt");
            using var fs = new FileStream(path, FileMode.CreateNew, FileAccess.Write);
            var buffer = new byte[8192];
            Array.Fill(buffer, (byte)'a');
            long remaining = byteCount;
            while (remaining > 0)
            {
                var n = (int)Math.Min(buffer.Length, remaining);
                fs.Write(buffer, 0, n);
                remaining -= n;
            }
            return path;
        }

        private static long Bytes(string path) => new FileInfo(path).Length;

        [Fact]
        public void Threshold_Is_Exactly_2MiB()
            => Assert.Equal(2_097_152L, FileSizeGuard.MaxEditableBytes);

        [Theory]
        // 阈值 -1：未超限，可编辑
        [InlineData(FileSizeGuard.MaxEditableBytes - 1, false)]
        // 阈值：等于上限，仍可编辑（严格大于才算超限）
        [InlineData(FileSizeGuard.MaxEditableBytes, false)]
        // 阈值 +1：超限，禁止编辑
        [InlineData(FileSizeGuard.MaxEditableBytes + 1, true)]
        public void IsOversized_PreciseToOneByte(long byteCount, bool expectedOversized)
        {
            var path = MakeAsciiFile(byteCount);
            try
            {
                Assert.Equal(byteCount, Bytes(path));
                Assert.Equal(expectedOversized, FileSizeGuard.IsOversized(path));
            }
            finally { File.Delete(path); }
        }

        [Fact]
        public void OversizedFile_IsPreviewOnly_AndSaveNeverCorrupts()
        {
            // 阈值 +1 byte：必须超限
            var path = MakeAsciiFile(FileSizeGuard.MaxEditableBytes + 1);
            try
            {
                var vm = new DocumentViewModel(path, "big.txt", isReadonly: false);

                Assert.True(vm.IsOversized);
                Assert.False(vm.CanEdit);
                Assert.EndsWith(FileSizeGuard.TruncationMarker, vm.Content, StringComparison.Ordinal);

                // 即便绕过 UI 直接调 Save，也不能把截断内容写回
                vm.Save();
                Assert.Equal(FileSizeGuard.MaxEditableBytes + 1, Bytes(path));
            }
            finally { File.Delete(path); }
        }

        [Fact]
        public void FileAtThreshold_IsEditable_AndSaveWritesFullContent()
        {
            // 恰好等于阈值：未超限，可编辑，保存后内容完整
            var path = MakeAsciiFile(FileSizeGuard.MaxEditableBytes);
            try
            {
                var vm = new DocumentViewModel(path, "edge.txt", isReadonly: false);

                Assert.False(vm.IsOversized);
                Assert.True(vm.CanEdit);
                Assert.Equal(FileSizeGuard.MaxEditableBytes, vm.Content.Length);
                Assert.False(FileSizeGuard.IsTruncatedContent(vm.Content));

                vm.Content += "X"; // 追加 1 字节
                vm.Save();
                Assert.Equal(FileSizeGuard.MaxEditableBytes + 1, Bytes(path));
            }
            finally { File.Delete(path); }
        }

        [Fact]
        public void OneByteBelowThreshold_IsEditableAndFull()
        {
            var path = MakeAsciiFile(FileSizeGuard.MaxEditableBytes - 1);
            try
            {
                var vm = new DocumentViewModel(path, "small.txt", isReadonly: false);
                Assert.False(vm.IsOversized);
                Assert.True(vm.CanEdit);
                Assert.Equal(FileSizeGuard.MaxEditableBytes - 1, vm.Content.Length);
            }
            finally { File.Delete(path); }
        }

        [Fact]
        public void GrowingFromBelowToAboveThreshold_WhileEditing_SavesFullContent()
        {
            // 场景：1.9 MiB 打开文件（可编辑）→ 编辑中追加 0.2 MiB → 保存。
            const long startBytes = 1_900_000;               // < 2 MiB，可编辑
            const int appendedChars = 200_000;               // ASCII 1 字节/字符 → 总 2,100,000 > 2 MiB
            var path = MakeAsciiFile(startBytes);
            try
            {
                var vm = new DocumentViewModel(path, "growing.txt", isReadonly: false);
                Assert.False(vm.IsOversized);
                Assert.True(vm.CanEdit);
                Assert.Equal(startBytes, vm.Content.Length);

                // 模拟用户在编辑模式下追加内容（完整内容，无截断标记）
                vm.Content += new string('b', appendedChars);
                Assert.False(FileSizeGuard.IsTruncatedContent(vm.Content));

                vm.Save();

                // 关键：完整写入 2,100,000 字节，不能丢数据、不能被阈值拦截
                Assert.Equal(startBytes + appendedChars, Bytes(path));
                Assert.False(FileSizeGuard.IsTruncatedContent(vm.Content));

                // 保存后状态刷新：文件已超限，后续打开为只读；当前会话内容仍完整
                Assert.True(vm.IsOversized);
                Assert.False(vm.CanEdit);
            }
            finally { File.Delete(path); }
        }

        [Fact]
        public void TruncatedPreview_ContentCanNeverBeSaved_RegardlessOfCanEdit()
        {
            // 超限文件打开得到的是截断预览；即便外部强行改 CanEdit 相关条件，
            // Save 也必须因截断标记而拒绝写盘（保险丝）。
            var path = MakeAsciiFile(FileSizeGuard.MaxEditableBytes + 1);
            try
            {
                var vm = new DocumentViewModel(path, "oversized.txt", isReadonly: false);
                var before = Bytes(path);
                Assert.True(FileSizeGuard.IsTruncatedContent(vm.Content));

                vm.Save();
                Assert.Equal(before, Bytes(path)); // 文件未被改动
            }
            finally { File.Delete(path); }
        }
    }
}
