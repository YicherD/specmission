using Avalonia;
using Avalonia.Collections;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.Threading;
using AvaloniaEdit;
using AvaloniaEdit.TextMate;
using SpecMission.Core.Ui;
using SpecMission.UI.Highlighting;
using SpecMission.UI.ViewModels;
using StreamMark.Avalonia;
using StreamMark.Avalonia.Extensions;
using StreamMark.Avalonia.Plugins;
using StreamMark.RaTeX;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using TextMateSharp.Grammars;
using SpecMission.Core.State;

namespace SpecMission.UI.Views
{
    /// <summary>
    /// 文档内容渲染器：
    ///   预览：Markdown 渲染只读 / 代码与纯文本语法高亮只读 / 图片预览；
    ///   编辑：AvaloniaEdit + TextMate 语法高亮可写（Markdown 显示原始文本并高亮）。
    /// 字号基准来自 config.json 的 ui.textScale。
    /// </summary>
    public partial class DocumentView : UserControl
    {
        private DocumentViewModel? _vm;
        private double _scale = 1.0;
        private IDisposable? _textMateInstallation;
        private Bitmap? _bitmap;
        // XAML 轮廓预览：重绘委托，尺寸变化时按可用宽高自适应缩放
        private Action<double, double>? _xamlRedraw;

        public DocumentView()
        {
            InitializeComponent();
            _scale = Core.State.AppSettings.Load().Ui.TextScale;
            // 主题订阅放到 OnAttached：OnDetached 会退订，重新挂载时须重新订阅，否则主题切换失效。
        }

        /// <summary>主题切换后重建内容：编辑器的背景/高亮主题必须跟着换。</summary>
        private void OnThemeChanged() => BuildContent();

        protected override void OnDataContextChanged(EventArgs e)
        {
            base.OnDataContextChanged(e);
            Bind();
        }

        protected override void OnAttachedToVisualTree(Avalonia.VisualTreeAttachmentEventArgs e)
        {
            base.OnAttachedToVisualTree(e);
            App.ThemeChanged -= OnThemeChanged;
            App.ThemeChanged += OnThemeChanged; // 幂等订阅，detach→attach 后主题切换仍生效
            Bind();
        }

        protected override void OnDetachedFromVisualTree(Avalonia.VisualTreeAttachmentEventArgs e)
        {
            if (_vm != null) _vm.PropertyChanged -= OnVmPropertyChanged;
            App.ThemeChanged -= OnThemeChanged;
            ReleaseResources();
            base.OnDetachedFromVisualTree(e);
        }

        private void Bind()
        {
            if (_vm != null) _vm.PropertyChanged -= OnVmPropertyChanged;
            _vm = DataContext as DocumentViewModel;
            if (_vm != null) _vm.PropertyChanged += OnVmPropertyChanged;
            BuildContent();
        }

        private void OnVmPropertyChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(DocumentViewModel.IsEditMode))
                BuildContent();
            else if (e.PropertyName == nameof(DocumentViewModel.Content) && !(_vm?.IsEditMode ?? false))
                BuildContent(); // 外部变更重载后刷新预览；编辑中由编辑器自身显示最新文本
        }

        private void ReleaseResources()
        {
            _textMateInstallation?.Dispose();
            _textMateInstallation = null;
            _bitmap?.Dispose();
            _bitmap = null;
            _xamlRedraw = null;
        }

        /// <summary>
        /// 预览渲染器注册表：按 FileKind 注册，加新预览类型只需注册一项，不改 BuildContent。
        /// 外部扩展（如 xaml/axaml 可视化预览）也可通过 RegisterPreview 注入自己的 renderer。
        /// </summary>
        private static readonly Dictionary<FileKind, Action<DocumentView, DocumentViewModel>> PreviewRenderers = new()
        {
            [FileKind.Image] = (v, vm) => v.BuildImage(vm),
            [FileKind.Markdown] = (v, vm) => v.BuildMarkdown(vm),
            [FileKind.Code] = (v, vm) => v.BuildHighlightedPreview(vm),
            [FileKind.PlainText] = (v, vm) => v.BuildHighlightedPreview(vm),
            [FileKind.Xaml] = (v, vm) => v.BuildXamlOutline(vm)
        };

        /// <summary>注册/替换某类型的预览渲染器（扩展点）。</summary>
        public static void RegisterPreview(FileKind kind, Action<DocumentView, DocumentViewModel> renderer)
            => PreviewRenderers[kind] = renderer;

        private void BuildContent()
        {
            var vm = _vm;
            if (vm == null) return;
            ReleaseResources();

            if (vm.IsEditMode && vm.CanEdit)
            {
                BuildEdit(vm);
                return;
            }

            if (PreviewRenderers.TryGetValue(vm.Kind, out var render))
                render(this, vm);
            else
                Content = new TextBlock
                {
                    Text = "[no preview for this file type]",
                    HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Center,
                    VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center
                };
        }

        /// <summary>取当前主题的资源画刷（找不到时用 fallback）。</summary>
        private static Brush ThemeBrush(string key, string fallback)
        {
            var app = Application.Current;
            if (app != null && app.TryGetResource(key, app.ActualThemeVariant, out var value) && value is Brush brush)
                return brush;
            return new SolidColorBrush(Color.Parse(fallback));
        }

        /// <summary>编辑模式：AvaloniaEdit + TextMate，语法高亮且可写；配色随明暗主题切换。</summary>
        private void BuildEdit(DocumentViewModel vm)
        {
            var isLight = Application.Current?.ActualThemeVariant == ThemeVariant.Light;
            var editor = new TextEditor
            {
                Text = vm.Content,
                FontFamily = "Consolas",
                FontSize = 14 * _scale,
                ShowLineNumbers = true,
                Margin = new Thickness(4),
                Background = ThemeBrush("PanelBg", isLight ? "#FFFFFF" : "#1E1E1E"),
                Foreground = ThemeBrush("TextBody", isLight ? "#1A1A1A" : "#D4D4D4")
            };

            var registry = new RegistryOptions(isLight ? ThemeName.LightPlus : ThemeName.DarkPlus);
            var installation = editor.InstallTextMate(registry);
            _textMateInstallation = installation;
            var language = registry.GetLanguageByExtension(Path.GetExtension(vm.FilePath));
            if (language != null)
                installation.SetGrammar(registry.GetScopeByLanguageId(language.Id));

            // 输入即同步到内存（脏标记），失焦/退出编辑时由文档模型决定是否写盘。
            editor.TextChanged += (_, _) =>
            {
                var text = editor.Text ?? "";
                if (!string.Equals(text, vm.Content, StringComparison.Ordinal))
                    vm.Content = text;
            };
            editor.AddHandler(KeyDownEvent, (_, e) =>
            {
                if (e.Key != Key.S || !e.KeyModifiers.HasFlag(KeyModifiers.Control)) return;
                vm.Content = editor.Text ?? "";
                vm.Save();
                e.Handled = true;
            }, RoutingStrategies.Tunnel);

            Content = editor;
        }

        private static string MapLanguage(string path) => Path.GetExtension(path).ToLowerInvariant() switch
        {
            ".cs" => "cs",
            ".cpp" or ".h" or ".hpp" or ".cc" => "cpp",
            ".java" => "java",
            ".js" or ".jsx" or ".mjs" => "js",
            ".ts" or ".tsx" => "ts",
            ".py" => "py",
            ".go" => "go",
            ".rs" => "rs",
            ".json" => "json",
            ".xml" or ".axaml" or ".csproj" or ".props" or ".config" => "xml",
            ".sh" or ".ps1" or ".bat" or ".cmd" => "sh",
            ".sql" => "sql",
            ".yml" or ".yaml" => "yaml",
            ".md" => "md",
            _ => ""
        };

        private void ApplyServices(MarkdownView view, bool withMath)
        {
            var services = new MarkdownServices
            {
                CodeBlocks = new CodeBlockOptions { CollapseAfterLines = int.MaxValue },
                Plugins = new IMarkdownPlugin[] { CodeHighlight.PluginInstance },
                Math = withMath ? RaTeXMathRenderer.Shared : null
            };
            view.SetValue(MarkdownServices.ServicesProperty, services);
        }

        /// <summary>代码/文本预览：StreamMark 代码块 + TextMate 高亮，只读。</summary>
        private void BuildHighlightedPreview(DocumentViewModel vm)
        {
            var lang = MapLanguage(vm.FilePath);
            var view = new MarkdownView { Markdown = "```" + lang + "\n" + vm.Content + "\n```" };
            view.SetValue(TextElement.FontSizeProperty, 14 * _scale);
            ApplyServices(view, withMath: false);
            Content = new ScrollViewer
            {
                Focusable = false,
                Content = view,
                Padding = new Thickness(4),
                HorizontalScrollBarVisibility = ScrollBarVisibility.Auto
            };
        }

        /// <summary>Markdown 预览：StreamMark 渲染 + RaTeX 公式，只读。</summary>
        private void BuildMarkdown(DocumentViewModel vm)
        {
            var view = new MarkdownView { Markdown = vm.Content };
            view.SetValue(TextElement.FontSizeProperty, 14 * _scale);
            ApplyServices(view, withMath: true);
            Content = new ScrollViewer
            {
                Focusable = false,
                Content = view,
                Padding = new Thickness(4),
                HorizontalScrollBarVisibility = ScrollBarVisibility.Auto
            };
        }

        private void BuildImage(DocumentViewModel vm)
        {
            try
            {
                var bitmap = new Bitmap(vm.FilePath);
                _bitmap = bitmap;
                var image = new Image
                {
                    Source = bitmap,
                    Stretch = Stretch.Uniform,
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    VerticalAlignment = VerticalAlignment.Center
                };
                Content = new ScrollViewer
                {
                    Focusable = false,
                    Content = image,
                    HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                    VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                    Padding = new Thickness(4)
                };
            }
            catch
            {
                Content = new TextBlock
                {
                    Text = "[image preview unavailable] " + vm.FilePath,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                };
            }
        }

        // 窄框标签缩写：完整名称放 ToolTip，标签只留短名，避免 "Butto..." 这种无效截断。
        private static readonly Dictionary<string, string> ControlShortNames = new(StringComparer.OrdinalIgnoreCase)
        {
            ["Button"] = "Btn", ["TextBlock"] = "Txt", ["TextBox"] = "TBox",
            ["StackPanel"] = "Stack", ["ScrollViewer"] = "Scroll", ["ItemsControl"] = "Items",
            ["TreeView"] = "Tree", ["ListBox"] = "List", ["DataGrid"] = "DGrid",
            ["GridSplitter"] = "Split", ["ToggleSwitch"] = "Tog", ["CheckBox"] = "Chk",
            ["ComboBox"] = "Combo", ["Rectangle"] = "Rect", ["Image"] = "Img",
            ["UserControl"] = "UC", ["TabControl"] = "Tabs", ["WrapPanel"] = "Wrap",
            ["DockPanel"] = "Dock", ["UniformGrid"] = "UGrid", ["Viewbox"] = "View"
        };

        private static string ShortControlName(string name)
            => ControlShortNames.TryGetValue(name, out var shortName) ? shortName : name;

        private static string ThicknessText(SpecMission.Core.Ui.ThicknessValue t)
            => Math.Round(t.Left) + "," + Math.Round(t.Top) + "," + Math.Round(t.Right) + "," + Math.Round(t.Bottom);

        /// <summary>XAML 轻量轮廓预览：把 XAML 解析成元素树，用矩形体现层级/尺寸/边距，不实例化真实控件。</summary>
        private void BuildXamlOutline(DocumentViewModel vm)
        {
            // XAML 轮廓预览视觉参数集中于此，避免散落的 magic number
            const double fallbackRootWidth = 1200;
            const double fallbackViewportHeight = 640;
            const double scaleMargin = 20;
            const double minBoxWidth = 40;
            const double minBoxHeight = 16;
            const double dynamicListMinHeight = 30;
            const double splitterThickness = 2;
            const double containerFillOpacity = 0.14;
            const double controlFillOpacity = 0.07;
            const double minFontSize = 10;
            const double fontSizeFactor = 12;
            const double labelTopOffset = -2;
            const int maxLabelLines = 2;

            // 从应用资源解析 {StaticResource key} 的尺寸值
            double? ResolveResource(string key)
            {
                try
                {
                    var app = Application.Current;
                    if (app != null && app.TryGetResource(key, app.ActualThemeVariant, out var v))
                    {
                        if (v is double d) return d;
                        if (v is Thickness t) return Math.Max(t.Left, t.Top);
                        if (v is int i) return i;
                    }
                }
                catch { }
                return null;
            }

            var root = SpecMission.Core.Ui.XamlOutlineParser.Parse(vm.Content, ResolveResource);
            if (root == null)
            {
                Content = new TextBlock
                {
                    Text = vm.IsOversized
                        ? CoreText.T("ui.xamlOversized")
                        : CoreText.T("ui.xamlParseFailed"),
                    Foreground = ThemeBrush("TextError", "#E06C75"),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                };
                return;
            }

            var textBrush = ThemeBrush("TextBody", "#222222");

            // 12 级色板：相邻层色相拉开（蓝/橙/绿/紫/金/青/红/靛/黄绿/粉/蓝绿/棕），
            // 深层不再和浅层撞色；边框饱和、填充低透明，文字仍用主题前景色保证对比度。
            var levelColors = new[]
            {
                "#4A90D9", "#E07A3F", "#4CAF6D", "#B45BC4", "#D9AC3F", "#3FA7C0",
                "#D65C6A", "#7C8FD6", "#6FAE3F", "#C96FA8", "#4F9E9E", "#A8794F"
            }.Select(Color.Parse).ToArray();

            // scale 由预览区实际宽度决定（宽度自适应），每轮重绘按当前可用宽度算
            Control Render(SpecMission.Core.Ui.XamlOutlineNode node, double scale, int depth)
            {
                // 边框用饱和层级色，填充用同色系低透明度——既是独立色块，又能一眼区分层级，
                // 半透明叠在主题底色上，明/暗主题都适用；容器比控件略深以示包含关系。
                var levelColor = levelColors[depth % levelColors.Length];
                var levelBrush = new SolidColorBrush(levelColor);
                var fillBrush = new SolidColorBrush(levelColor)
                {
                    Opacity = node.IsContainer ? containerFillOpacity : controlFillOpacity
                };
                // 标签紧贴矩形左上角：小字号、紧凑写法，避免窄框里全被截断成 "..."
                // 估算框宽：显式 Width 按当前缩放算；Stretch 元素宽度未知，按"有余量"处理。
                // 窄框只留缩写名，完整名称/尺寸/行列定义/源行号全部放 ToolTip，避免 "Butto..." 这类无效截断。
                var estimatedWidth = node.Width.HasValue ? node.Width.Value * scale : 0;
                var narrow = estimatedWidth > 0 && estimatedWidth < 110;
                var rawName = node.IsContainer
                    ? (node.Name == node.Tag ? node.Tag : node.Tag + "·" + node.Name)
                    : node.Name;
                var displayName = narrow
                    ? ShortControlName(node.Tag) + (node.Name == node.Tag ? "" : "·" + node.Name)
                    : rawName;
                var dim = !narrow && (node.Width.HasValue || node.Height.HasValue)
                    ? " [" + (node.Width.HasValue ? Math.Round(node.Width.Value) : "?") +
                      "×" + (node.Height.HasValue ? Math.Round(node.Height.Value) : "?") + "]"
                    : "";
                var text = string.IsNullOrWhiteSpace(node.Text) ? "" : " \"" + node.Text + "\"";
                // Grid 定义与子元素位置：宽裕时直接标注，拥挤时只放 ToolTip。
                var gridInfo = "";
                if (!narrow && node.Layout == SpecMission.Core.Ui.LayoutKind.Grid &&
                    (node.RowDefs.Count > 0 || node.ColumnDefs.Count > 0))
                    gridInfo = " ⟨r:" + SpecMission.Core.Ui.XamlOutlineParser.FormatDefs(node.RowDefs) +
                               " c:" + SpecMission.Core.Ui.XamlOutlineParser.FormatDefs(node.ColumnDefs) + "⟩";
                var posInfo = !narrow && (node.GridRow >= 0 || node.GridColumn >= 0)
                    ? " @" + Math.Max(0, node.GridRow) + "," + Math.Max(0, node.GridColumn)
                    : "";
                var label = new TextBlock
                {
                    Text = "L" + depth + " " + displayName + dim + gridInfo + posInfo + text +
                           (node.IsDynamicList ? CoreText.T("ui.listMarker") : ""),
                    FontSize = Math.Max(minFontSize, fontSizeFactor * scale),
                    Foreground = textBrush, // 高对比主题前景色：同色系文字叠同色系填充会看不清
                    Background = Brushes.Transparent, // 标签整块可命中（互斥变体的点击/右键只认标签）
                    TextWrapping = TextWrapping.Wrap,
                    MaxLines = maxLabelLines,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    // 负上边距：文字贴到矩形上边框（不做叠加错开，所有标签统一左上角）。
                    Margin = new Thickness(0, labelTopOffset, 0, 0),
                    VerticalAlignment = VerticalAlignment.Top
                };
                if (node.IsConditional) label.Text += CoreText.T("ui.conditionalMarker");
                if (node.IsTruncated) label.Text += CoreText.T("ui.truncatedMarker");

                // ToolTip：始终给出完整信息——标签、XAML 源行号、父容器位置、Grid 定义、尺寸/边距/文本、条件标记。
                TextBlock BuildTip()
                {
                    var lines = new List<string>
                    {
                        "L" + depth + "  " + node.Tag +
                        (node.Name == node.Tag ? "" : " · " + node.Name)
                    };
                    if (node.LineNumber > 0)
                        lines.Add(CoreText.T("ui.tipLine") + " " + node.LineNumber + "  (" + vm.Title + ")");
                    var position = new List<string>();
                    if (node.SiblingIndex >= 0) position.Add("index=" + node.SiblingIndex);
                    position.Add("Layout=" + node.Layout);
                    if (node.GridRow >= 0 || node.GridColumn >= 0 || node.GridColumnSpan > 1)
                        position.Add("Grid.Row=" + Math.Max(0, node.GridRow) +
                                     " Grid.Column=" + Math.Max(0, node.GridColumn) +
                                     (node.GridColumnSpan > 1 ? " Grid.ColumnSpan=" + node.GridColumnSpan : ""));
                    if (node.VerticalAlignment != SpecMission.Core.Ui.OutlineVAlign.None)
                        position.Add("VerticalAlignment=" + node.VerticalAlignment);
                    if (node.Dock != SpecMission.Core.Ui.DockKind.None)
                        position.Add("DockPanel.Dock=" + node.Dock);
                    lines.Add(string.Join("  ", position));
                    var size = new List<string>();
                    if (node.Width.HasValue) size.Add("Width=" + Math.Round(node.Width.Value));
                    if (node.Height.HasValue) size.Add("Height=" + Math.Round(node.Height.Value));
                    if (node.MinWidth.HasValue) size.Add("MinWidth=" + Math.Round(node.MinWidth.Value));
                    if (node.MinHeight.HasValue) size.Add("MinHeight=" + Math.Round(node.MinHeight.Value));
                    if (size.Count > 0) lines.Add(string.Join("  ", size));
                    if (node.Margin.Horizontal > 0 || node.Margin.Vertical > 0)
                        lines.Add("Margin=" + ThicknessText(node.Margin));
                    if (node.Padding.Horizontal > 0 || node.Padding.Vertical > 0)
                        lines.Add("Padding=" + ThicknessText(node.Padding));
                    if (node.RowDefs.Count > 0)
                        lines.Add("RowDefinitions=" + SpecMission.Core.Ui.XamlOutlineParser.FormatDefs(node.RowDefs));
                    if (node.ColumnDefs.Count > 0)
                        lines.Add("ColumnDefinitions=" + SpecMission.Core.Ui.XamlOutlineParser.FormatDefs(node.ColumnDefs));
                    if (!string.IsNullOrWhiteSpace(node.Text)) lines.Add("Text=\"" + node.Text + "\"");
                    var flags = new List<string>();
                    if (node.IsConditional) flags.Add(CoreText.T("ui.conditionalMarker").Trim());
                    if (node.IsDynamicList) flags.Add(CoreText.T("ui.listMarker").Trim());
                    if (node.IsSplitter) flags.Add("GridSplitter");
                    if (node.IsTruncated) flags.Add(CoreText.T("ui.truncatedMarker").Trim());
                    if (flags.Count > 0) lines.Add(string.Join("  ", flags));
                    return new TextBlock
                    {
                        Text = string.Join("\n", lines),
                        TextWrapping = TextWrapping.Wrap,
                        MaxWidth = 360,
                        FontSize = 12
                    };
                }

                // 通用规则：按布局语义选容器——Vertical/None 用「按子元素数生成的 Star 行 Grid」，
                // 让子元素填满容器（StackPanel 只按内容高度排布，会留空白）；其它布局按各自语义。
                // 不对任何具体 XAML 文件或深度做特殊处理。
                Grid? autoRows = null;
                Panel childrenPanel;
                var normalCount = node.Children.Count(c => !c.IsConditional);
                // 条件行放顶部、不留空 Star 行：提示类（叶子+文本）只占 Auto，容器类占 Star 填满剩余空间。
                // 否则 EmptyHint 与内容 Grid 平分高度，主内容会被推到下半部分。
                // 带 Grid.Column / ColumnSpan 的条件元素是"同排不同列"的互斥变体（如输入框与 📎 按钮），
                // 必须留在同一行叠加，不能被拆成独立行；只有没有列信息的条件元素才单独占行。
                var condNoRow = node.Children.Where(c => c.IsConditional && c.GridRow < 0 &&
                    c.GridColumn < 0 && c.GridColumnSpan <= 1).ToList();
                var gridCondCount = condNoRow.Count;
                // 提示类条件元素（无子控件、只有文本）只占 Auto 行；含子控件的条件元素占 Star 填满。
                static bool CompactConditional(SpecMission.Core.Ui.XamlOutlineNode c)
                    => c.Children.Count == 0 && !string.IsNullOrWhiteSpace(c.Text);
                switch (node.Layout)
                {
                    case SpecMission.Core.Ui.LayoutKind.Horizontal:
                        childrenPanel = new StackPanel { Orientation = Orientation.Horizontal };
                        break;
                    case SpecMission.Core.Ui.LayoutKind.Wrap:
                        childrenPanel = new WrapPanel { Orientation = Orientation.Horizontal };
                        break;
                    case SpecMission.Core.Ui.LayoutKind.Grid:
                        childrenPanel = BuildGrid(node, scale, condNoRow);
                        break;
                    case SpecMission.Core.Ui.LayoutKind.Dock:
                        childrenPanel = new DockPanel();
                        break;
                    default:
                        autoRows = new Grid();
                        foreach (var c in condNoRow)
                            autoRows.RowDefinitions.Add(new RowDefinition(
                                CompactConditional(c) ? GridLength.Auto : GridLength.Star));
                        for (var i = 0; i < normalCount; i++)
                            autoRows.RowDefinitions.Add(new RowDefinition(GridLength.Star));
                        childrenPanel = autoRows;
                        break;
                }
                var nextAutoRow = 0;
                var nextConditionalRow = 0;
                for (var i = 0; i < node.Children.Count; i++)
                {
                    var child = node.Children[i];
                    var view = Render(child, scale, depth + 1);
                    if (autoRows != null)
                    {
                        Grid.SetRow(view, child.IsConditional
                            ? nextConditionalRow++
                            : gridCondCount + nextAutoRow++);
                    }
                    else if (childrenPanel is DockPanel dock)
                    {
                        var d = child.Dock switch
                        {
                            SpecMission.Core.Ui.DockKind.Left => Dock.Left,
                            SpecMission.Core.Ui.DockKind.Right => Dock.Right,
                            SpecMission.Core.Ui.DockKind.Top => Dock.Top,
                            SpecMission.Core.Ui.DockKind.Bottom => Dock.Bottom,
                            _ => Dock.Left
                        };
                        DockPanel.SetDock(view, d);
                    }
                    else if (childrenPanel is Grid grid)
                    {
                        // BuildGrid 已在顶部预置条件行（全部条件时为 Star），其余行整体下移 gridCondCount。
                        int row = child.GridRow;
                        if (row >= 0) row += gridCondCount;
                        else
                        {
                            if (child.IsConditional && child.GridColumn < 0 && child.GridColumnSpan <= 1)
                            {
                                row = nextConditionalRow++;
                            }
                            else if (child.GridColumn >= 0 || child.GridColumnSpan > 1)
                            {
                                // 同排不同列（含 ColumnSpan 变体）：都落在同一行，保证按钮与输入框水平对齐
                                row = gridCondCount;
                                if (grid.RowDefinitions.Count == 0)
                                    grid.RowDefinitions.Add(new RowDefinition(GridLength.Star));
                            }
                            else
                            {
                                row = gridCondCount + nextAutoRow++;
                                while (row >= grid.RowDefinitions.Count)
                                    grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
                            }
                        }
                        int col = child.GridColumn;
                        if (col < 0)
                        {
                            col = 0;
                            if (grid.ColumnDefinitions.Count == 0)
                                grid.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Star));
                        }
                        Grid.SetRow(view, Math.Min(row, grid.RowDefinitions.Count - 1));
                        Grid.SetColumn(view, Math.Min(col, Math.Max(0, grid.ColumnDefinitions.Count - 1)));
                        if (child.GridColumnSpan > 1)
                            Grid.SetColumnSpan(view, Math.Min(child.GridColumnSpan,
                                Math.Max(1, grid.ColumnDefinitions.Count)));
                    }
                    childrenPanel.Children.Add(view);
                }

                // 同一格里叠加的互斥变体（IsVisible 切换）：默认只显示第一个标签，
                // 点击任一框循环切换、右键菜单直接选择；其余框淡化且标签隐藏，避免文字糊成一团。
                if (childrenPanel is Grid cellGrid)
                {
                    // 只把真正互斥的条件元素归为一组：IsVisible 绑定互为取反（X / !X）。
                    // 独立开关（如 SupportsImageInput 的 📎 按钮）与输入框共存，不能算变体。
                    static string BindingCore(string raw)
                    {
                        var s = raw.Trim();
                        if (s.StartsWith("{Binding", StringComparison.OrdinalIgnoreCase))
                            s = s.Substring("{Binding".Length).Trim().TrimEnd('}');
                        var i = s.IndexOfAny(new[] { ',', ' ' });
                        return (i >= 0 ? s.Substring(0, i) : s).Trim();
                    }
                    static bool Complement(string a, string b)
                    {
                        var x = BindingCore(a);
                        var y = BindingCore(b);
                        return x.Length > 0 && y.Length > 0 &&
                               x.TrimStart('!') == y.TrimStart('!') &&
                               x.StartsWith('!') != y.StartsWith('!');
                    }
                    var cells = new Dictionary<int, List<Control>>();
                    foreach (var v in cellGrid.Children.OfType<Control>())
                    {
                        if (v.Tag is not ValueTuple<TextBlock, bool, string> tag || !tag.Item2) continue;
                        var row = Grid.GetRow(v);
                        if (!cells.TryGetValue(row, out var list)) cells[row] = list = new List<Control>();
                        list.Add(v);
                    }
                    foreach (var rowList in cells.Values)
                    {
                        var group = rowList.Where(v => v.Tag is ValueTuple<TextBlock, bool, string> vt &&
                            rowList.Any(o => !ReferenceEquals(o, v) &&
                                o.Tag is ValueTuple<TextBlock, bool, string> ot &&
                                Complement(ot.Item3, vt.Item3))).ToList();
                        if (group.Count < 2) continue;
                        var active = 0;
                        void ApplyVariant(int index)
                        {
                            active = index;
                            for (var k = 0; k < group.Count; k++)
                            {
                                if (group[k].Tag is ValueTuple<TextBlock, bool, string> t)
                                    t.Item1.IsVisible = k == active;
                                // 未激活的变体整体不接收指针，否则顶层跨列面板会吞掉下面标签的点击。
                                group[k].IsHitTestVisible = k == active;
                                group[k].Opacity = k == active ? 1.0 : 0.45;
                            }
                        }
                        ApplyVariant(0);
                        var menu = new ContextMenu();
                        for (var k = 0; k < group.Count; k++)
                        {
                            var idx = k;
                            var tag = group[k].Tag as ValueTuple<TextBlock, bool, string>?;
                            var item = new MenuItem
                            {
                                Header = tag?.Item1.Text ?? ("variant " + (k + 1))
                            };
                            item.Click += (_, _) => ApplyVariant(idx);
                            menu.Items.Add(item);
                        }
                        // 交互只挂在标签上：点击框内部（子控件/空白）不切换、不弹菜单。
                        foreach (var v in group)
                        {
                            if (v.Tag is not ValueTuple<TextBlock, bool, string> t) continue;
                            var lab = t.Item1;
                            lab.ContextMenu = menu;
                            lab.AddHandler(InputElement.PointerReleasedEvent, (_, ev) =>
                            {
                                ev.Handled = true;
                                ApplyVariant((active + 1) % group.Count);
                            }, RoutingStrategies.Bubble);
                        }
                    }
                }

                // 两行 Grid：标签 Auto、内容 *。让 childrenPanel 吃掉 Border 的全部剩余高度，
                // 否则 StackPanel 只按内容高度排布，L1 的 * 行撑不满 L0，底部留大片空白。
                var body = new Grid();
                body.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
                body.RowDefinitions.Add(new RowDefinition(GridLength.Star));
                Grid.SetRow(label, 0);
                body.Children.Add(label);
                Grid.SetRow(childrenPanel, 1);
                body.Children.Add(childrenPanel);

                // 条件可见元素用虚线边框（设计惯例：虚线=可选/条件），不再整体半透明——
                // 半透明会连文字一起压淡；虚线只改变边框样式，文字与填充保持清晰。
                // Avalonia Border 不支持虚线，用 Grid + Rectangle(StrokeDashArray) 通用实现，不针对任何文件。
                Control box;
                if (node.IsConditional && !node.IsSplitter)
                {
                    var dashed = new Grid();
                    dashed.Children.Add(new Avalonia.Controls.Shapes.Rectangle
                    {
                        Fill = fillBrush,
                        Stroke = levelBrush,
                        StrokeThickness = 1,
                        StrokeDashArray = new AvaloniaList<double> { 4, 3 },
                        RadiusX = 3,
                        RadiusY = 3
                    });
                    dashed.Children.Add(new Border
                    {
                        Padding = node.Children.Count > 0 ? new Thickness(3, 1, 3, 3) : new Thickness(1),
                        Child = body
                    });
                    box = dashed;
                }
                else
                {
                    box = new Border
                    {
                        Background = fillBrush,
                        BorderBrush = levelBrush,
                        BorderThickness = new Thickness(depth == 0 ? 2 : 1),
                        CornerRadius = new CornerRadius(3),
                        Padding = node.Children.Count > 0 ? new Thickness(2, 0, 2, 2) : new Thickness(0),
                        Child = body
                    };
                }
                if (!node.IsSplitter && node.VerticalAlignment != SpecMission.Core.Ui.OutlineVAlign.None)
                    box.VerticalAlignment = node.VerticalAlignment switch
                    {
                        SpecMission.Core.Ui.OutlineVAlign.Top => Avalonia.Layout.VerticalAlignment.Top,
                        SpecMission.Core.Ui.OutlineVAlign.Center => Avalonia.Layout.VerticalAlignment.Center,
                        SpecMission.Core.Ui.OutlineVAlign.Bottom => Avalonia.Layout.VerticalAlignment.Bottom,
                        _ => Avalonia.Layout.VerticalAlignment.Stretch
                    };
                box.Margin = ToThickness(node.Margin, scale);
                box.ClipToBounds = true; // 内容超出框宽直接裁掉，避免窄框里的长标签盖到相邻框
                box.Tag = (label, node.IsConditional, node.VisibilityExpression); // 供真正互斥变体分组用
                ToolTip.SetTip(box, BuildTip()); // 详细信息（含 XAML 行号）统一放 ToolTip

                // D：分隔条画成 2px 细条，不画标签/内边距，纵向拉伸填满所在格
                if (node.IsSplitter)
                {
                    if (box is Border sb)
                    {
                        sb.Background = levelBrush;
                        sb.BorderThickness = new Thickness(0);
                        sb.Padding = new Thickness(0);
                        sb.Child = null;
                    }
                    box.Width = Math.Max(1, (node.Width ?? splitterThickness) * scale);
                    box.MinHeight = 0;
                    box.VerticalAlignment = VerticalAlignment.Stretch;
                    return box;
                }

                if (node.Width.HasValue) box.Width = Math.Max(minBoxWidth, node.Width.Value * scale);
                else box.HorizontalAlignment = HorizontalAlignment.Stretch;
                // 根节点不固定高度：让边框包住全部内容（含每层标签），避免 L1 溢出 L0 下边框；
                // 内容超出预览视口时由 ScrollViewer 提供滚动条。
                if (node.Height.HasValue && depth > 0)
                    box.MinHeight = Math.Max(minBoxHeight, node.Height.Value * scale);
                else if (node.IsDynamicList) box.MinHeight = dynamicListMinHeight; // 动态列表占位高度
                return box;
            }

            Grid BuildGrid(SpecMission.Core.Ui.XamlOutlineNode node, double scale,
                IReadOnlyList<SpecMission.Core.Ui.XamlOutlineNode> condChildren)
            {
                var g = new Grid();
                // 条件行预置在顶部，避免追加到底部后被空 Star 行挤下去；提示类只占 Auto。
                foreach (var c in condChildren)
                    g.RowDefinitions.Add(new RowDefinition(
                        c.Children.Count == 0 && !string.IsNullOrWhiteSpace(c.Text)
                            ? GridLength.Auto : GridLength.Star));
                var rows = node.RowDefs.Count > 0
                    ? (IEnumerable<SpecMission.Core.Ui.GridLengthDef>)node.RowDefs
                    // 没有显式定义时，条件行已经覆盖了子元素，不能再加一条空 Star 行吃掉剩余高度。
                    : condChildren.Count == 0
                        ? new[] { SpecMission.Core.Ui.GridLengthDef.Star() }
                        : Array.Empty<SpecMission.Core.Ui.GridLengthDef>();
                var cols = node.ColumnDefs.Count > 0
                    ? (IEnumerable<SpecMission.Core.Ui.GridLengthDef>)node.ColumnDefs
                    : new[] { SpecMission.Core.Ui.GridLengthDef.Star() };
                foreach (var def in rows)
                    g.RowDefinitions.Add(new RowDefinition(ToGridLength(def, scale)));
                foreach (var def in cols)
                    g.ColumnDefinitions.Add(new ColumnDefinition(ToGridLength(def, scale)));
                return g;
            }

            static GridLength ToGridLength(SpecMission.Core.Ui.GridLengthDef def, double scale)
                => def.Kind switch
                {
                    SpecMission.Core.Ui.GridLengthKind.Auto => GridLength.Auto,
                    SpecMission.Core.Ui.GridLengthKind.Pixel => new GridLength(Math.Max(1, def.Value * scale)),
                    _ => new GridLength(Math.Max(0.0001, def.Value), GridUnitType.Star)
                };

            // 宽度自适应：按 ScrollViewer 实际可用宽度 / 根 XAML 宽度 计算缩放，只缩小不放大。
            var viewer = new ScrollViewer
            {
                Focusable = false,
                Padding = new Thickness(8),
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Auto // 超宽内容可横向滚动，不再不可见
            };
            double lastWidth = 0, lastHeight = 0;
            double fitScale = 1.0;   // 按可用宽度算出的自适应基准（只缩小不放大）
            double userZoom = 1.0;   // Ctrl+滚轮的手动倍率，叠加在 fitScale 上
            Control? baseView = null;
            ScaleTransform? zoomTransform = null;
            LayoutTransformControl? layoutBox = null;
            double baseFitScale = -1;
            void Redraw(double availableWidth, double availableHeight, bool force = false)
            {
                // 轻量节流：尺寸变化很小时不调整布局，减少拖动分隔条时的抖动；
                // 手动缩放必须强制更新（尺寸没变，但倍率变了）。
                if (!force && lastWidth > 0 && Math.Abs(availableWidth - lastWidth) < 6 &&
                    Math.Abs(availableHeight - lastHeight) < 6) return;
                lastWidth = availableWidth;
                lastHeight = availableHeight;
                var rootWidth = root.Width.HasValue && root.Width.Value > 0 ? root.Width.Value : fallbackRootWidth;
                var margin = scaleMargin; // 左右 Padding + 一点余量
                fitScale = availableWidth > margin
                    ? Math.Min(1.0, (availableWidth - margin) / rootWidth)
                    : 1.0;
                // 基础树按"适应宽度"渲染一次（字号/边距按 fitScale 已算好，不会因缩放变小）。
                // 只有窗口尺寸真的改变才重建；滚轮缩放仅改 LayoutTransform，不重建 → 不再闪烁。
                if (baseView == null || Math.Abs(baseFitScale - fitScale) > 0.001)
                {
                    baseFitScale = fitScale;
                    baseView = Render(root, fitScale, 0);
                    if (layoutBox == null)
                    {
                        zoomTransform = new ScaleTransform(userZoom, userZoom);
                        layoutBox = new LayoutTransformControl
                        {
                            Child = baseView,
                            LayoutTransform = zoomTransform
                        };
                        viewer.Content = layoutBox;
                    }
                    else layoutBox.Child = baseView;
                }
                zoomTransform!.ScaleX = zoomTransform.ScaleY = userZoom;
                // 根框至少填满视口高度：MinHeight 是基础逻辑值，需除以手动倍率。
                var verticalPadding = viewer.Padding.Top + viewer.Padding.Bottom;
                if (baseView is Control rootView && availableHeight > verticalPadding)
                    rootView.MinHeight = (availableHeight - verticalPadding) / userZoom;
            }
            _xamlRedraw = (w, h) => Redraw(w, h);

            // Ctrl+滚轮：以鼠标光标位置为中心缩放（重绘后按比例修正 Offset，使光标下的内容点不动）。
            viewer.AddHandler(InputElement.PointerWheelChangedEvent, (_, e) =>
            {
                if (!e.KeyModifiers.HasFlag(KeyModifiers.Control)) return;
                e.Handled = true;
                var p = e.GetPosition(viewer);
                var oldZoom = Math.Max(0.0001, userZoom);
                // 每格 1.08 倍（原来 1.2 太跳）；触控板的连续 Delta 也能平滑叠加，单帧最多 3 格。
                var steps = Math.Clamp(e.Delta.Y, -3, 3);
                userZoom = Math.Clamp(userZoom * Math.Pow(1.08, steps), 0.4, 6.0);
                var ratio = userZoom / oldZoom;
                var anchorX = viewer.Offset.X + p.X;
                var anchorY = viewer.Offset.Y + p.Y;
                Redraw(lastWidth, lastHeight, force: true);
                var target = new Vector(Math.Max(0, anchorX * ratio - p.X),
                                        Math.Max(0, anchorY * ratio - p.Y));
                // Offset 要等新内容的 DesiredSize/Extent 算完后再设，否则会被布局重置。
                Dispatcher.UIThread.Post(() => viewer.Offset = target);
            }, RoutingStrategies.Tunnel);

            // 双击预览：回到"适应宽度"的初始倍率（自适应仍保留，作为初始取景与复位基准）。
            viewer.AddHandler(InputElement.DoubleTappedEvent, (_, e) =>
            {
                e.Handled = true;
                userZoom = 1.0;
                Redraw(lastWidth, lastHeight, force: true);
                viewer.Offset = new Vector(0, 0);
            }, RoutingStrategies.Tunnel);

            viewer.SizeChanged += (_, e) =>
            {
                if (e.NewSize.Width > 0 && ReferenceEquals(Content, viewer))
                    _xamlRedraw?.Invoke(e.NewSize.Width, e.NewSize.Height);
            };
            Content = viewer;
            Redraw(Bounds.Width > 0 ? Bounds.Width : fallbackRootWidth,
                   Bounds.Height > 0 ? Bounds.Height : fallbackViewportHeight);
        }

        private static Thickness ToThickness(SpecMission.Core.Ui.ThicknessValue t, double scale)
            => new(t.Left * scale, t.Top * scale, t.Right * scale, t.Bottom * scale);
    }
}
