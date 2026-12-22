using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Xml;
using System.Xml.Linq;

namespace SpecMission.Core.Ui
{
    public enum LayoutKind { None, Vertical, Horizontal, Grid, Dock, Wrap }
    public enum DockKind { None, Left, Right, Top, Bottom }
    public enum GridLengthKind { Auto, Star, Pixel }
    public enum OutlineVAlign { None, Top, Center, Bottom, Stretch }

    /// <summary>Grid 行列定义：类型 + 数值（Star 的权重 / Pixel 的像素）。</summary>
    public readonly struct GridLengthDef
    {
        public GridLengthKind Kind { get; }
        public double Value { get; }
        public GridLengthDef(GridLengthKind kind, double value) { Kind = kind; Value = value; }
        public static GridLengthDef Star(double w = 1) => new(GridLengthKind.Star, w);
        public static GridLengthDef Auto => new(GridLengthKind.Auto, 0);
        public static GridLengthDef Pixel(double v) => new(GridLengthKind.Pixel, v);
    }

    /// <summary>XAML 轮廓节点：轻量预览用，只保留结构与尺寸/边距信息，不实例化真实控件。</summary>
    public sealed class XamlOutlineNode
    {
        public string Name { get; set; } = "";
        public string Tag { get; set; } = "";            // 元素名（去掉命名空间前缀）
        public bool IsContainer { get; set; }            // 容器 vs 控件（影响矩形配色）
        public bool IsSplitter { get; set; }             // GridSplitter：画成 2px 细条
        public bool IsDynamicList { get; set; }          // ItemsControl/TreeView：动态内容占位
        public bool IsConditional { get; set; }          // IsVisible 由绑定/标记扩展决定，运行时可能隐藏
        public bool IsTruncated { get; set; }            // 层级/节点数超限被截断，避免深嵌套递归栈溢出
        public double? Width { get; set; }
        public double? Height { get; set; }
        public double? MinWidth { get; set; }
        public double? MinHeight { get; set; }
        public ThicknessValue Margin { get; set; }
        public ThicknessValue Padding { get; set; }
        public int GridRow { get; set; } = -1;
        public int GridColumn { get; set; } = -1;
        public int GridColumnSpan { get; set; } = 1;
        /// <summary>VerticalAlignment：预览里按钮底对齐等语义靠它还原。</summary>
        public OutlineVAlign VerticalAlignment { get; set; } = OutlineVAlign.None;
        /// <summary>原始 IsVisible 绑定表达式，用于判断哪些条件元素是真正的互斥变体（X vs !X）。</summary>
        public string VisibilityExpression { get; set; } = "";
        /// <summary>在父容器子元素中的序号（0-based），用于预览 ToolTip 的位置信息。</summary>
        public int SiblingIndex { get; set; } = -1;
        /// <summary>元素在源 XAML 中的起始行号（1-based，未在源里时为 0）。</summary>
        public int LineNumber { get; set; }
        /// <summary>父容器如何排布子元素。</summary>
        public LayoutKind Layout { get; set; } = LayoutKind.Vertical;
        /// <summary>Grid 的行列定义（含 Auto/*/固定值）。</summary>
        public List<GridLengthDef> RowDefs { get; } = new();
        public List<GridLengthDef> ColumnDefs { get; } = new();
        /// <summary>元素的文本内容（Text/Content/PlaceholderText），用于预览显示。</summary>
        public string Text { get; set; } = "";
        /// <summary>本元素在 DockPanel 里的 Dock 方向。</summary>
        public DockKind Dock { get; set; } = DockKind.None;
        public List<XamlOutlineNode> Children { get; } = new();
    }

    /// <summary>轻量 Thickness（不依赖 Avalonia，便于 Core 层单测）。</summary>
    public readonly struct ThicknessValue
    {
        public double Left { get; }
        public double Top { get; }
        public double Right { get; }
        public double Bottom { get; }
        public ThicknessValue(double uniform) => Left = Top = Right = Bottom = uniform;
        public ThicknessValue(double l, double t, double r, double b)
        { Left = l; Top = t; Right = r; Bottom = b; }
        public double Horizontal => Left + Right;
        public double Vertical => Top + Bottom;
    }

    /// <summary>
    /// 把 XAML 当 XML 解析成元素轮廓树：过滤非视觉元素（样式/资源/模板/属性元素），
    /// 提取 Width/Height/Margin/Padding/Grid.Row/Column。尺寸支持字面值与 {StaticResource key}
    /// （通过外部传入的 resourceResolver 查询实际值）。
    /// 增强：内联 Grid 定义、Style Setter 尺寸、IsVisible 近似过滤、GridSplitter、动态列表标记。
    /// </summary>
    public static class XamlOutlineParser
    {
        // 容器类（画成"容器"配色）
        private static readonly HashSet<string> Containers = new(StringComparer.OrdinalIgnoreCase)
        {
            "Window", "UserControl", "Border", "Grid", "StackPanel", "DockPanel", "WrapPanel",
            "ScrollViewer", "TabControl", "ItemsControl", "Canvas", "UniformGrid", "Panel", "Viewbox"
        };

        // 明确跳过（连同其子树）的非视觉元素
        private static readonly HashSet<string> SkipSubtree = new(StringComparer.OrdinalIgnoreCase)
        {
            "Style", "Setter", "ControlTemplate", "DataTemplate", "ItemsPanelTemplate",
            "ResourceDictionary", "SolidColorBrush", "LinearGradientBrush", "Thickness",
            "CornerRadius", "ScaleTransform", "TranslateTransform", "TransformGroup",
            "ToolTip", "ContextMenu", "Flyout", "MenuFlyout"
        };

        // 内容由运行时数据生成（静态 XAML 只有一个标签），预览里标注占位
        private static readonly HashSet<string> DynamicLists = new(StringComparer.OrdinalIgnoreCase)
        {
            "ItemsControl", "TreeView", "ListBox", "DataGrid"
        };

        // 防御深嵌套/超大 XAML：限制递归深度与节点数，避免 StackOverflow（不可捕获）与 UI 卡死
        private const int MaxDepth = 64;
        private const int MaxNodes = 2000;

        /// <summary>把 Grid 行列定义格式化为紧凑文本（Auto / * / 2* / 240px），供预览标签与 ToolTip 显示。</summary>
        public static string FormatDefs(IReadOnlyList<GridLengthDef> defs)
            => string.Join(",", defs.Select(d => d.Kind switch
            {
                GridLengthKind.Auto => "Auto",
                GridLengthKind.Pixel => Math.Round(d.Value) + "px",
                _ => Math.Abs(d.Value - 1) < 0.0001 ? "*" : d.Value.ToString("0.#", CultureInfo.InvariantCulture) + "*"
            }));

        /// <summary>解析 XAML；失败返回 null（UI 层据此显示错误提示）。</summary>
        public static XamlOutlineNode? Parse(string xaml, Func<string, double?>? resourceResolver = null)
        {
            try
            {
                // SetLineInfo：保留元素在源 XAML 中的行号，预览 ToolTip 用（不影响结构解析）。
                var doc = XDocument.Parse(xaml, LoadOptions.SetLineInfo);
                if (doc.Root == null || IsStaticHidden(doc.Root)) return null;
                var styles = CollectStyles(doc.Root, resourceResolver);
                var count = 0;
                return Build(doc.Root, resourceResolver, styles, 0, ref count);
            }
            catch (System.Xml.XmlException) { return null; }
            catch (ArgumentException) { return null; }
        }

        /// <summary>B：收集 Window.Styles / Styles 里简单 selector 的 Setter 尺寸作为控件尺寸兜底。</summary>
        private static Dictionary<string, Dictionary<string, string>> CollectStyles(
            XElement root, Func<string, double?>? resolver)
        {
            var result = new Dictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase);
            var stylesRoot = root.Elements().FirstOrDefault(e =>
            {
                var n = e.Name.LocalName;
                return n.Equals("Styles", StringComparison.OrdinalIgnoreCase) ||
                       (n.Contains('.') && n.Split('.').Last().Equals("Styles", StringComparison.OrdinalIgnoreCase));
            });
            if (stylesRoot == null) return result;
            foreach (var style in stylesRoot.Elements().Where(e => e.Name.LocalName == "Style"))
            {
                var tag = SimpleSelectorTag(Attr(style, "Selector"));
                if (tag == null) continue;
                foreach (var setter in style.Elements().Where(e => e.Name.LocalName == "Setter"))
                {
                    var prop = Attr(setter, "Property");
                    var value = Attr(setter, "Value");
                    if (string.IsNullOrEmpty(prop) || string.IsNullOrEmpty(value)) continue;
                    if (!result.TryGetValue(tag, out var props))
                    {
                        props = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                        result[tag] = props;
                    }
                    props[prop] = value;
                }
            }
            return result;
        }

        /// <summary>只接受简单 selector（如 Button），跳过模板/伪类/后代等复杂选择器。</summary>
        private static string? SimpleSelectorTag(string? selector)
        {
            if (string.IsNullOrWhiteSpace(selector)) return null;
            var s = selector.Trim();
            if (s.Any(c => char.IsWhiteSpace(c) || c == '/' || c == ':' || c == '>' || c == '.')) return null;
            return s;
        }

        private static XamlOutlineNode? Build(
            XElement el, Func<string, double?>? resolver,
            Dictionary<string, Dictionary<string, string>> styles, int depth, ref int nodeCount)
        {
            // 深度/节点数超限：不再递归，由父节点标记截断。防止构造型 XAML 触发栈溢出。
            if (depth > MaxDepth || nodeCount >= MaxNodes) return null;
            nodeCount++;
            var tag = el.Name.LocalName;
            var node = new XamlOutlineNode
            {
                Tag = tag,
                Name = Attr(el, "x:Name", "Name") ?? tag,
                IsContainer = Containers.Contains(tag),
                IsSplitter = tag.Equals("GridSplitter", StringComparison.OrdinalIgnoreCase),
                IsDynamicList = DynamicLists.Contains(tag),
                IsConditional = IsConditionalVisibility(el),
                Width = Dim(el, "Width", resolver),
                Height = Dim(el, "Height", resolver),
                MinWidth = Dim(el, "MinWidth", resolver),
                MinHeight = Dim(el, "MinHeight", resolver),
                Margin = Thickness(Attr(el, "Margin"), resolver),
                Padding = Thickness(Attr(el, "Padding"), resolver),
                Text = SimplifyText(
                    Attr(el, "Text", "Content", "PlaceholderText", "Header") ??
                    el.Nodes().OfType<XText>().FirstOrDefault()?.Value?.Trim() ?? ""),
                LineNumber = el is IXmlLineInfo lineInfo && lineInfo.HasLineInfo()
                    ? lineInfo.LineNumber : 0
            };

            // D：GridSplitter 在列定义里占 2px，补一个显式尺寸避免被最小宽度撑大
            if (node.IsSplitter)
            {
                var dir = Attr(el, "ResizeDirection") ?? "";
                if (dir.Equals("Rows", StringComparison.OrdinalIgnoreCase)) node.Height = 2;
                else node.Width = 2;
            }

            // B：Style Setter 尺寸兜底（如 Button Height={StaticResource CtrlH}）
            if (styles.TryGetValue(tag, out var props))
            {
                if (!node.Width.HasValue && props.TryGetValue("Width", out var w))
                    node.Width = ParseDim(w, resolver) is var wv && wv > 0 ? wv : null;
                if (!node.Height.HasValue && props.TryGetValue("Height", out var h))
                    node.Height = ParseDim(h, resolver) is var hv && hv > 0 ? hv : null;
                if (node.Padding.Horizontal == 0 && node.Padding.Vertical == 0 &&
                    props.TryGetValue("Padding", out var p))
                    node.Padding = Thickness(p, resolver);
            }

            // A：内联 Grid 定义（RowDefinitions="Auto,*" / ColumnDefinitions="240,*"）
            ParseInlineDefs(Attr(el, "RowDefinitions"), resolver, node.RowDefs);
            ParseInlineDefs(Attr(el, "ColumnDefinitions"), resolver, node.ColumnDefs);

            var row = Attr(el, "Grid.Row");
            var col = Attr(el, "Grid.Column");
            var colSpan = Attr(el, "Grid.ColumnSpan");
            var isVisibleRaw = Attr(el, "IsVisible");
            if (isVisibleRaw != null && isVisibleRaw.Trim().StartsWith("{", StringComparison.Ordinal))
                node.VisibilityExpression = isVisibleRaw.Trim();
            if (int.TryParse(row, out var r)) node.GridRow = r;
            if (int.TryParse(col, out var c)) node.GridColumn = c;
            if (int.TryParse(colSpan, out var cs) && cs > 1) node.GridColumnSpan = cs;
            node.VerticalAlignment = (Attr(el, "VerticalAlignment") ?? "").ToLowerInvariant() switch
            {
                "top" => OutlineVAlign.Top,
                "center" => OutlineVAlign.Center,
                "bottom" => OutlineVAlign.Bottom,
                "stretch" => OutlineVAlign.Stretch,
                _ => OutlineVAlign.None
            };
            var dockRaw = Attr(el, "DockPanel.Dock");
            node.Dock = dockRaw?.ToLowerInvariant() switch
            {
                "left" => DockKind.Left, "right" => DockKind.Right,
                "top" => DockKind.Top, "bottom" => DockKind.Bottom,
                _ => DockKind.None
            };

            // 本元素的布局方式：按容器类型 + Orientation
            node.Layout = tag.ToLowerInvariant() switch
            {
                "grid" or "uniformgrid" => LayoutKind.Grid,
                "dockpanel" => LayoutKind.Dock,
                "wrappanel" => LayoutKind.Wrap,
                "stackpanel" => (Attr(el, "Orientation")?.ToLowerInvariant() == "horizontal")
                    ? LayoutKind.Horizontal : LayoutKind.Vertical,
                _ => node.IsContainer ? LayoutKind.Vertical : LayoutKind.None
            };

            foreach (var child in el.Elements())
            {
                var childTag = child.Name.LocalName;
                // XAML 属性元素在某些解析下 LocalName 含前缀（如 "Grid.RowDefinitions"）
                var simpleTag = childTag.Contains('.') ? childTag.Split('.').Last() : childTag;

                // 通用规则：只有静态 IsVisible="False" 才跳过；绑定/标记扩展的条件可见元素保留并标注，
                // 不给任何具体 XAML 文件做运行时状态猜测。
                if (IsStaticHidden(child)) continue;

                // RowDefinitions/ColumnDefinitions：不画，但解析每个定义项的 Height/Width
                if (simpleTag == "RowDefinitions")
                {
                    ParseDefElements(child, "RowDefinition", resolver, node.RowDefs);
                    continue;
                }
                if (simpleTag == "ColumnDefinitions")
                {
                    ParseDefElements(child, "ColumnDefinition", resolver, node.ColumnDefs);
                    continue;
                }
                // 属性元素（名字含 '.'）或跳过列表 → 不画，也不深入
                if (childTag.Contains('.') || SkipSubtree.Contains(simpleTag)) continue;
                // 纯描边装饰覆盖层（无内容/文本/背景、IsHitTestVisible=False，如窗口边缘描边）：
                // 不是布局组件，且不能算"截断"，直接跳过以免与同格真实元素标签重叠。
                if (IsDecorativeOverlay(child)) continue;
                var childNode = Build(child, resolver, styles, depth + 1, ref nodeCount);
                if (childNode != null)
                {
                    childNode.SiblingIndex = node.Children.Count;
                    node.Children.Add(childNode);
                }
                else node.IsTruncated = true;
            }
            return node;
        }

        private static bool IsDecorativeOverlay(XElement el)
            => el.Name.LocalName.Equals("Border", StringComparison.OrdinalIgnoreCase) &&
               el.Elements().All(c => c.Name.LocalName.Contains('.')) &&
               string.IsNullOrWhiteSpace(
                   Attr(el, "Text", "Content", "PlaceholderText", "Header") ??
                   el.Nodes().OfType<XText>().FirstOrDefault()?.Value?.Trim() ?? "") &&
               Attr(el, "Width") == null && Attr(el, "Height") == null &&
               Attr(el, "Background") == null &&
               "False".Equals(Attr(el, "IsHitTestVisible"), StringComparison.OrdinalIgnoreCase);

        private static void ParseInlineDefs(string? raw, Func<string, double?>? resolver, List<GridLengthDef> target)
        {
            if (string.IsNullOrWhiteSpace(raw) || target.Count > 0) return;
            foreach (var part in raw.Split(new[] { ',', ' ' }, StringSplitOptions.RemoveEmptyEntries))
                target.Add(ParseGridLen(part, resolver));
        }

        private static void ParseDefElements(
            XElement parent, string defTag, Func<string, double?>? resolver, List<GridLengthDef> target)
        {
            if (target.Count > 0) return;
            var lenAttr = defTag == "RowDefinition" ? "Height" : "Width";
            foreach (var d in parent.Elements().Where(x => x.Name.LocalName == defTag))
                target.Add(ParseGridLen(Attr(d, lenAttr), resolver));
            if (target.Count == 0) target.Add(GridLengthDef.Star());
        }

        /// <summary>通用规则：IsVisible="False" 是静态隐藏，直接跳过。</summary>
        private static bool IsStaticHidden(XElement el)
        {
            var v = Attr(el, "IsVisible");
            return !string.IsNullOrWhiteSpace(v) &&
                   v.Trim().Equals("False", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>通用规则：IsVisible 为 {Binding}/{...} 标记扩展时运行时条件可见，标注但不猜测状态。</summary>
        private static bool IsConditionalVisibility(XElement el)
        {
            var v = Attr(el, "IsVisible");
            return !string.IsNullOrWhiteSpace(v) && v.Trim().StartsWith("{", StringComparison.Ordinal);
        }

        /// <summary>把 {Binding X, ...} / {x:Static A.B} 简化成短标记，避免长表达式把预览标签撑爆。</summary>
        private static string SimplifyText(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return raw;
            var s = raw.Trim();
            if (!s.StartsWith("{", StringComparison.Ordinal)) return raw;
            if (s.StartsWith("{Binding", StringComparison.OrdinalIgnoreCase))
                return "↔"; // 绑定运行时才有真实值，预览里用极短标记，不让长表达式撑宽控件框
            if (s.StartsWith("{x:Static", StringComparison.OrdinalIgnoreCase))
                return "«" + (s.TrimEnd('}').Split('.').LastOrDefault() ?? "") + "»";
            var head = s.TrimStart('{').Split(new[] { ',', ' ' }, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "";
            return "{" + head + "}";
        }

        private static string? Attr(XElement el, string name, params string[] alts)
        {
            foreach (var n in new[] { name }.Concat(alts))
            {
                var local = n.Split(':').Last();
                var attr = el.Attributes().FirstOrDefault(a =>
                    string.Equals(a.Name.LocalName, local, StringComparison.OrdinalIgnoreCase));
                if (attr != null) return attr.Value;
            }
            return null;
        }

        private static double? Dim(XElement el, string name, Func<string, double?>? resolver)
        {
            var raw = Attr(el, name);
            if (string.IsNullOrWhiteSpace(raw)) return null;
            var v = ParseDim(raw, resolver);
            return v > 0 ? v : null;
        }

        private static double ParseDim(string raw, Func<string, double?>? resolver)
        {
            raw = raw.Trim();
            if (raw.StartsWith("{", StringComparison.Ordinal) && raw.Contains("Resource"))
            {
                var key = raw.Split(new[] { ' ', '}', ',' }, StringSplitOptions.RemoveEmptyEntries)
                    .LastOrDefault(x => !x.StartsWith("{") && !x.EndsWith("}"));
                if (key != null && resolver != null)
                {
                    var v = resolver(key);
                    if (v.HasValue) return v.Value;
                }
                return 0;
            }
            return double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) ? d : 0;
        }

        private static GridLengthDef ParseGridLen(string? raw, Func<string, double?>? resolver)
        {
            if (string.IsNullOrWhiteSpace(raw)) return GridLengthDef.Star();
            raw = raw.Trim();
            if (raw.Equals("Auto", StringComparison.OrdinalIgnoreCase)) return GridLengthDef.Auto;
            if (raw == "*") return GridLengthDef.Star();
            if (raw.EndsWith("*", StringComparison.Ordinal) &&
                double.TryParse(raw.Substring(0, raw.Length - 1), NumberStyles.Float, CultureInfo.InvariantCulture, out var w))
                return GridLengthDef.Star(w);
            var px = ParseDim(raw, resolver);
            return px > 0 ? GridLengthDef.Pixel(px) : GridLengthDef.Star();
        }

        private static ThicknessValue Thickness(string? raw, Func<string, double?>? resolver)
        {
            if (string.IsNullOrWhiteSpace(raw)) return new ThicknessValue(0);
            var parts = raw.Split(new[] { ',', ' ' }, StringSplitOptions.RemoveEmptyEntries);
            var vals = parts.Select(p => ParseDim(p, resolver)).ToArray();
            // Avalonia Thickness 语义：1=四边；2=(水平,垂直)；3=(左,上/下,右)；4=(左,上,右,下)
            return vals.Length switch
            {
                1 => new ThicknessValue(vals[0]),
                2 => new ThicknessValue(vals[0], vals[1], vals[0], vals[1]),
                3 => new ThicknessValue(vals[0], vals[1], vals[2], vals[1]),
                4 => new ThicknessValue(vals[0], vals[1], vals[2], vals[3]),
                _ => new ThicknessValue(0)
            };
        }
    }
}
