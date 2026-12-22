using StreamMark.Avalonia.Plugins;
using StreamMark.Highlighting.TextMate;
using TextMateSharp.Grammars;

namespace SpecMission.UI.Highlighting
{
    /// <summary>
    /// 共享 TextMate 高亮器：首次构造会加载语法，放到启动时预热，
    /// 避免打开代码文件时出现约 1 秒延迟。
    /// </summary>
    public static class CodeHighlight
    {
        public static readonly string[] Languages =
        {
            "cs", "cpp", "java", "js", "ts", "py", "go", "rs", "json", "xml", "sh", "sql", "yaml", "md", "diff"
        };

        private static readonly Lazy<TextMateSyntaxHighlighter> Highlighter = new(
            () => new TextMateSyntaxHighlighter(ThemeName.DarkPlus, ThemeName.LightPlus));

        private static readonly Lazy<IMarkdownPlugin> Plugin = new(
            () => new TextMatePlugin(Highlighter.Value, Languages));

        public static IMarkdownPlugin PluginInstance => Plugin.Value;

        public static void WarmUp() => _ = Plugin.Value;
    }
}
