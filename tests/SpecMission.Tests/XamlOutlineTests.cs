using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using SpecMission.Core.Ui;
using Xunit;

namespace SpecMission.Tests
{
    public class XamlOutlineTests
    {
        [Fact]
        public void ParsesHierarchyDimensionsAndMargins()
        {
            const string xaml = """
                <Window xmlns="https://github.com/avaloniaui" Width="1200" Height="620" Padding="8,4">
                  <Window.Styles>
                    <Style Selector="Button"><Setter Property="Height" Value="24"/></Style>
                  </Window.Styles>
                  <Grid ColumnDefinitions="240,*" Margin="6,2">
                    <Border Grid.Column="0" Width="240" Height="500" Margin="8,4,4,4">
                      <TextBlock Text="hi" />
                    </Border>
                    <Button Grid.Column="1" Content="OK" Width="{StaticResource BtnW}" />
                  </Grid>
                </Window>
                """;

            var root = XamlOutlineParser.Parse(xaml, key => key == "BtnW" ? 26 : (double?)null);
            Assert.NotNull(root);
            Assert.Equal("Window", root!.Tag);
            Assert.Equal(1200, root.Width);
            Assert.Equal(4, root.Padding.Top);
            // Window.Styles 子树被过滤
            Assert.Single(root.Children);
            var grid = root.Children[0];
            Assert.Equal("Grid", grid.Tag);
            Assert.Equal(6, grid.Margin.Left); // Margin="6,2" → 水平6/垂直2
            Assert.Equal(2, grid.Children.Count);
            var border = grid.Children[0];
            Assert.True(border.IsContainer);
            Assert.Equal(240, border.Width);
            Assert.Equal(8, border.Margin.Left);
            var button = grid.Children[1];
            Assert.False(button.IsContainer);
            Assert.Equal(26, button.Width); // StaticResource 解析
            Assert.Equal(24, button.Height); // B：Style Setter Height=24 兜底
            Assert.Equal("OK", button.Text); // Content 文本提取
        }

        [Fact]
        public void InvalidXamlReturnsNull()
            => Assert.Null(XamlOutlineParser.Parse("<Window><broken>"));

        [Fact]
        public void ExtractsLayoutDirectionsAndGridDefinitions()
        {
            const string xaml = """
                <Window xmlns="https://github.com/avaloniaui">
                  <StackPanel Orientation="Horizontal">
                    <Button Content="A" DockPanel.Dock="Left" />
                  </StackPanel>
                  <Grid>
                    <Grid.RowDefinitions><RowDefinition Height="Auto"/><RowDefinition Height="*"/></Grid.RowDefinitions>
                    <Grid.ColumnDefinitions><ColumnDefinition Width="240"/><ColumnDefinition Width="*"/><ColumnDefinition Width="2"/></Grid.ColumnDefinitions>
                    <TextBlock Grid.Row="1" Grid.Column="2" Text="x" />
                  </Grid>
                  <DockPanel>
                    <Button DockPanel.Dock="Right" Content="B" />
                  </DockPanel>
                </Window>
                """;
            var root = XamlOutlineParser.Parse(xaml);
            Assert.NotNull(root);
            var sp = root!.Children[0];
            Assert.Equal(SpecMission.Core.Ui.LayoutKind.Horizontal, sp.Layout);
            var grid = root.Children[1];
            Assert.Equal(SpecMission.Core.Ui.LayoutKind.Grid, grid.Layout);
            Assert.Equal(2, grid.RowDefs.Count);
            Assert.Equal(SpecMission.Core.Ui.GridLengthKind.Auto, grid.RowDefs[0].Kind);
            Assert.Equal(3, grid.ColumnDefs.Count);
            Assert.Equal(240, grid.ColumnDefs[0].Value); // Width="240" → Pixel
            Assert.Equal(SpecMission.Core.Ui.GridLengthKind.Pixel, grid.ColumnDefs[0].Kind);
            var tb = grid.Children[0];
            Assert.Equal(1, tb.GridRow);
            Assert.Equal(2, tb.GridColumn);
            var dock = root.Children[2];
            Assert.Equal(SpecMission.Core.Ui.LayoutKind.Dock, dock.Layout);
            Assert.Equal(SpecMission.Core.Ui.DockKind.Right, dock.Children[0].Dock);
        }

        [Fact]
        public void ParsesInlineGridDefinitionsAndVisibilityAndSplitters()
        {
            const string xaml = """
                <Window xmlns="https://github.com/avaloniaui">
                  <Grid RowDefinitions="Auto,*" ColumnDefinitions="240,2,*,2,360">
                    <Border IsVisible="False">gone</Border>
                    <Border IsVisible="{Binding HasBackgroundJobs}">jobs</Border>
                    <TreeView Grid.Column="0">tree</TreeView>
                    <GridSplitter Grid.Column="1" ResizeDirection="Columns" />
                    <Border Grid.Column="2" IsVisible="{Binding HasOpenMission}">main</Border>
                    <Border Grid.Column="4" IsVisible="{Binding !HasPendingInteraction}">input</Border>
                    <ItemsControl Grid.Column="4">log</ItemsControl>
                  </Grid>
                </Window>
                """;
            var root = XamlOutlineParser.Parse(xaml);
            Assert.NotNull(root);
            var grid = root!.Children[0];

            // A：内联 Grid 定义
            Assert.Equal(2, grid.RowDefs.Count);
            Assert.Equal(SpecMission.Core.Ui.GridLengthKind.Auto, grid.RowDefs[0].Kind);
            Assert.Equal(SpecMission.Core.Ui.GridLengthKind.Star, grid.RowDefs[1].Kind);
            Assert.Equal(5, grid.ColumnDefs.Count);
            Assert.Equal(240, grid.ColumnDefs[0].Value);
            Assert.Equal(2, grid.ColumnDefs[1].Value);

            // 通用规则：只有 IsVisible="False" 被跳过；{Binding} 条件可见元素全部保留并标注
            Assert.Equal(6, grid.Children.Count);
            Assert.True(grid.Children[0].IsConditional);  // HasBackgroundJobs
            Assert.True(grid.Children[3].IsConditional);  // HasOpenMission
            Assert.True(grid.Children[4].IsConditional);  // !HasPendingInteraction
            Assert.False(grid.Children[1].IsConditional); // TreeView 无条件

            // D/E：GridSplitter 细条 + 动态列表标记
            var tree = grid.Children[1];
            Assert.True(tree.IsDynamicList);
            var splitter = grid.Children[2];
            Assert.True(splitter.IsSplitter);
            Assert.Equal(2, splitter.Width);
            var items = grid.Children[5];
            Assert.True(items.IsDynamicList);
        }

        [Fact]
        public void ParsesRealMainWindowFaithfully()
        {
            var path = Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..",
                "src", "SpecMission.UI", "Views", "MainWindow.axaml");
            var root = XamlOutlineParser.Parse(File.ReadAllText(path), key => key switch
            {
                "CtrlH" => 24, "BtnW" => 26, "CellPad" => 6, "Gap" => 4, "Radius" => 4, "BtnPad" => 6,
                _ => (double?)null
            });
            Assert.NotNull(root);
            Assert.Equal(1200, root!.Width);
            Assert.Equal(620, root.Height);

            // MainColumns：5 列真实定义（240 / 2 / * / 2 / 360），含分隔条与动态列表
            var rootGrid = root.Children[0];
            var main = rootGrid.Children.Single(c => c.Name == "MainColumns");
            Assert.Equal(5, main.ColumnDefs.Count);
            Assert.Equal(240, main.ColumnDefs[0].Value);
            Assert.Equal(2, main.ColumnDefs[1].Value);
            Assert.Contains(main.Children, c => c.IsSplitter);
            Assert.Contains(Descendants(main), c => c.Tag == "TreeView" && c.IsDynamicList);

            // B：Button 的 Height 来自 Window.Styles 的 Setter（CtrlH=24）
            var titled = rootGrid.Children[0]; // 标题栏 Border
            var firstButton = Descendants(titled).First(c => c.Tag == "Button");
            Assert.Equal(24, firstButton.Height);

            // 通用规则：LogBorder 的 6 行元素全部保留，条件可见元素标注 IsConditional（不按运行状态猜测）
            var log = main.Children.Single(c => c.Name == "LogBorder");
            var logGrid = log.Children.Single();
            Assert.Equal(6, logGrid.RowDefs.Count);
            Assert.Equal(6, logGrid.Children.Count);
            Assert.Contains(logGrid.Children, c => c.IsConditional);
        }

        [Fact]
        public void DeeplyNestedXamlIsCappedWithoutStackOverflow()
        {
            var xaml = "<Window>" + string.Concat(Enumerable.Repeat("<Border>", 200)) +
                       "x" + string.Concat(Enumerable.Repeat("</Border>", 200)) + "</Window>";
            var root = XamlOutlineParser.Parse(xaml);
            Assert.NotNull(root);
            var node = root!;
            var depth = 0;
            while (node.Children.Count > 0) { node = node.Children[0]; depth++; }
            Assert.True(depth <= 65); // MaxDepth=64 截断，不会递归栈溢出
            Assert.True(node.IsTruncated);
        }

        [Fact]
        public void HugeNodeCountIsCapped()
        {
            var xaml = "<Window>" + string.Concat(Enumerable.Repeat("<Border/>", 3000)) + "</Window>";
            var root = XamlOutlineParser.Parse(xaml);
            Assert.NotNull(root);
            Assert.True(root!.Children.Count <= 2000); // MaxNodes 上限
            Assert.True(root.IsTruncated);
        }

        [Fact]
        public void ParsesInnerTextAndEdgeValues()
        {
            const string xaml = """
                <Window xmlns="https://github.com/avaloniaui">
                  <TextBlock>Hello</TextBlock>
                  <TextBlock Text="Explicit" IsVisible="True" />
                  <Border Margin="8" Padding="6,2,6,2">
                    <Grid ColumnDefinitions="2*,*"><Border Grid.Column="0" /></Grid>
                  </Border>
                  <ToolTip>Tooltip text</ToolTip>
                </Window>
                """;
            var root = XamlOutlineParser.Parse(xaml);
            Assert.NotNull(root);

            // 元素内层文本（无 Text 属性时取直接文本节点）
            Assert.Equal("Hello", root!.Children[0].Text);
            // 显式属性文本 + IsVisible="True" 保留且不标记条件
            Assert.Equal("Explicit", root.Children[1].Text);
            Assert.False(root.Children[1].IsConditional);
            // Thickness 1 值（四边相同）、4 值语义
            var border = root.Children[2];
            Assert.Equal(8, border.Margin.Left);
            Assert.Equal(8, border.Margin.Top);
            Assert.Equal(2, border.Padding.Top);
            // 2* 星号权重
            var grid = border.Children[0];
            Assert.Equal(SpecMission.Core.Ui.GridLengthKind.Star, grid.ColumnDefs[0].Kind);
            Assert.Equal(2, grid.ColumnDefs[0].Value);
            // SkipSubtree：ToolTip 连同子树被过滤
            Assert.DoesNotContain(root.Children, c => c.Tag == "ToolTip");
        }

        [Fact]
        public void CapturesSourceLineNumbersAndSiblingIndex()
        {
            const string xaml = """
                <Window xmlns="https://github.com/avaloniaui">
                  <Grid>
                    <Border />
                    <TextBlock Text="x" />
                  </Grid>
                </Window>
                """;
            var root = XamlOutlineParser.Parse(xaml);
            Assert.NotNull(root);
            Assert.Equal(1, root!.LineNumber);
            var grid = root.Children[0];
            Assert.Equal(2, grid.LineNumber);
            Assert.Equal(0, grid.SiblingIndex);
            Assert.Equal(3, grid.Children[0].LineNumber);
            Assert.Equal(4, grid.Children[1].LineNumber);
            Assert.Equal(1, grid.Children[1].SiblingIndex);
        }

        [Fact]
        public void ParsesColumnSpanAndVerticalAlignment()
        {
            const string xaml = """
                <Window xmlns="https://github.com/avaloniaui">
                  <Grid ColumnDefinitions="*,Auto">
                    <TextBox Grid.Column="0" VerticalAlignment="Stretch" />
                    <Button Grid.Column="1" VerticalAlignment="Bottom" />
                    <Border Grid.ColumnSpan="2" VerticalAlignment="Center" />
                  </Grid>
                </Window>
                """;
            var root = XamlOutlineParser.Parse(xaml);
            Assert.NotNull(root);
            var grid = root!.Children[0];
            Assert.Equal(0, grid.Children[0].GridColumn);
            Assert.Equal(SpecMission.Core.Ui.OutlineVAlign.Stretch, grid.Children[0].VerticalAlignment);
            Assert.Equal(1, grid.Children[1].GridColumn);
            Assert.Equal(SpecMission.Core.Ui.OutlineVAlign.Bottom, grid.Children[1].VerticalAlignment);
            Assert.Equal(2, grid.Children[2].GridColumnSpan);
            Assert.Equal(SpecMission.Core.Ui.OutlineVAlign.Center, grid.Children[2].VerticalAlignment);
        }

        [Fact]
        public void CapturesVisibilityBindingExpressions()
        {
            const string xaml = """
                <Window xmlns="https://github.com/avaloniaui">
                  <Grid>
                    <TextBox IsVisible="{Binding !HasPendingInteraction}" />
                    <Button IsVisible="{Binding SupportsImageInput}" />
                    <Border IsVisible="{Binding HasPendingInteraction}" />
                  </Grid>
                </Window>
                """;
            var root = XamlOutlineParser.Parse(xaml);
            Assert.NotNull(root);
            var grid = root!.Children[0];
            Assert.Equal("{Binding !HasPendingInteraction}", grid.Children[0].VisibilityExpression);
            Assert.Equal("{Binding SupportsImageInput}", grid.Children[1].VisibilityExpression);
            Assert.Equal("{Binding HasPendingInteraction}", grid.Children[2].VisibilityExpression);
        }

        [Fact]
        public void FormatsGridDefinitionsCompact()
        {
            Assert.Equal("Auto,*,2*", XamlOutlineParser.FormatDefs(new[]
            {
                SpecMission.Core.Ui.GridLengthDef.Auto,
                SpecMission.Core.Ui.GridLengthDef.Star(),
                SpecMission.Core.Ui.GridLengthDef.Star(2)
            }));
            Assert.Equal("240px,2px", XamlOutlineParser.FormatDefs(new[]
            {
                SpecMission.Core.Ui.GridLengthDef.Pixel(240),
                SpecMission.Core.Ui.GridLengthDef.Pixel(2)
            }));
        }

        [Fact]
        public void SkipsNonHitTestableOverlayBorder()
        {
            const string xaml = """
                <Window xmlns="https://github.com/avaloniaui"
                        xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
                  <Grid>
                    <Border x:Name="TitleBar" Grid.Row="0" />
                    <Border Grid.Row="0" Grid.RowSpan="3" BorderBrush="Green" BorderThickness="2" IsHitTestVisible="False" />
                  </Grid>
                </Window>
                """;
            var root = XamlOutlineParser.Parse(xaml);
            Assert.True(root != null, "parse returned null");
            var grid = root!.Children[0];
            Assert.False(root.IsTruncated);
            Assert.False(grid.IsTruncated);
            Assert.Single(grid.Children);
            Assert.Equal("TitleBar", grid.Children[0].Name);
        }

        [Fact]
        public void NullOrEmptyXamlReturnsNull()
        {
            Assert.Null(XamlOutlineParser.Parse(null!));
            Assert.Null(XamlOutlineParser.Parse(""));
            Assert.Null(XamlOutlineParser.Parse("   "));
        }

        private static IEnumerable<XamlOutlineNode> Descendants(XamlOutlineNode node)
        {
            foreach (var child in node.Children)
            {
                yield return child;
                foreach (var d in Descendants(child)) yield return d;
            }
        }
    }
}
