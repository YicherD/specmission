using System;
using System.IO;

namespace SpecMission.Core.State
{
    /// <summary>
    /// 大文件保护：超过阈值的文件只做截断预览、禁止编辑，杜绝"截断内容被写回"造成的数据损坏。
    /// 阈值以字节定义（不是字符数），便于精确测试与跨编码一致判定。
    /// </summary>
    public static class FileSizeGuard
    {
        /// <summary>可编辑文件上限：2 MiB = 2 × 1024 × 1024 = 2,097,152 字节（含边界）。</summary>
        public const long MaxEditableBytes = 2L * 1024 * 1024;

        /// <summary>截断预览末尾标记；Save 前据此二次拦截，防止绕过入口写坏文件。</summary>
        public const string TruncationMarker = "\n\n... (truncated at 2MB)";

        /// <summary>预览保留的字符数（与字节阈值独立，仅影响显示，不影响可编辑判定）。</summary>
        public const int MaxPreviewChars = 2_000_000;

        /// <summary>文件字节数是否超过可编辑上限（严格大于，等于上限仍可编辑）。</summary>
        public static bool IsOversized(string path)
        {
            if (string.IsNullOrEmpty(path) || !File.Exists(path)) return false;
            return new FileInfo(path).Length > MaxEditableBytes;
        }

        /// <summary>内容是否为截断预览（不可写回磁盘）。</summary>
        public static bool IsTruncatedContent(string? content)
            => content != null && content.EndsWith(TruncationMarker, StringComparison.Ordinal);
    }
}
