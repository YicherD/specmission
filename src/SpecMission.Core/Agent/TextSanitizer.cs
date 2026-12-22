using System.Text.RegularExpressions;

namespace SpecMission.Core.Agent
{
    /// <summary>
    /// 文本清洗：部分 OpenAI 兼容后端会把思考内联进正文（如 &lt;think&gt;...&lt;/think&gt;），
    /// 直接写入 plan.md / report.md 会污染产物。MAF 的 TextReasoningContent 已单独抽取，
    /// 这里只处理仍残留在 Text 中的内联标记。
    /// </summary>
    public static class TextSanitizer
    {
        private static readonly Regex CompleteThink = new(
            @"(?is)<think\s*>.*?</think\s*>|<thinking\s*>.*?</thinking\s*>|＜think＞.*?＜/think＞",
            RegexOptions.Compiled);

        private static readonly Regex TrailingThink = new(
            @"(?is)<think\s*>.*$|<thinking\s*>.*$|＜think＞.*$",
            RegexOptions.Compiled);

        /// <summary>移除内联思考块；无思考内容时原样返回。</summary>
        public static string StripInlineThinking(string? text)
        {
            if (string.IsNullOrEmpty(text)) return string.Empty;
            var cleaned = CompleteThink.Replace(text, string.Empty);
            return TrailingThink.Replace(cleaned, string.Empty).Trim();
        }
    }
}
