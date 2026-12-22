using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;
using SpecMission.UI.Highlighting;
using SpecMission.UI.ViewModels;
using StreamMark.Avalonia;
using StreamMark.Avalonia.Extensions;
using StreamMark.Avalonia.Plugins;
using StreamMark.RaTeX;
using System;

namespace SpecMission.UI.Views
{
    /// <summary>
    /// 会话条目：类 Zed 的紧凑「图标 + 标签」行，正文交给 StreamMark markdown 渲染。
    /// 卡片样式的边框/底色只用于用户消息、工具结果与错误，避免正文被框住。
    /// </summary>
    public partial class AgentEntryView : UserControl
    {
        public AgentEntryView()
        {
            InitializeComponent();

            var services = new MarkdownServices
            {
                CodeBlocks = new CodeBlockOptions { CollapseAfterLines = int.MaxValue },
                Plugins = new IMarkdownPlugin[] { CodeHighlight.PluginInstance },
                Math = RaTeXMathRenderer.Shared
            };
            Md.SetValue(MarkdownServices.ServicesProperty, services);
        }

        private void OnToggleEntry(object? sender, RoutedEventArgs e)
        {
            if ((sender as Button)?.DataContext is AgentLogEntry entry)
                entry.IsExpanded = !entry.IsExpanded;
        }

        protected override void OnDataContextChanged(EventArgs e)
        {
            base.OnDataContextChanged(e);
            if (DataContext is not AgentLogEntry entry) return;

            // 卡片配色交给 XAML 样式（DynamicResource），随主题自动切换；这里只管结构与显隐。
            Card.Classes.Set("card", entry.IsCard);
            HeaderRow.IsVisible = entry.ShowLabel;
        }
    }
}
