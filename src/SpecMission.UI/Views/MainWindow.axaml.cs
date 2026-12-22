using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Chrome;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using SpecMission.Core.Agent;
using SpecMission.UI.Icons;
using SpecMission.UI.Localization;
using SpecMission.UI.ViewModels;
using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using SpecMission.Core.State;

namespace SpecMission.UI.Views
{
    /// <summary>
    /// 主窗口：网格布局（标题栏 / 三栏主体 / 状态栏，每块各占独立单元格）
    ///   左：任务文件夹名称+操作按钮 / 树状列表
    ///   中：文件名及历史+操作按钮 / 编辑及预览
    ///   右：会话标题 / 上下文 / 提示词输入框 / 模型配置
    /// </summary>
    public partial class MainWindow : Avalonia.Controls.Window
    {
        private bool _wired;
        private MainViewModel? _vm;
        private bool _inLayout;
        private double _savedSidebarWidth = 240;
        private double _savedConversationWidth = 360;
        private TextBlock? _measureBlock;
        private string? _armedStopId;
        private Button? _armedStopButton;
        private readonly DispatcherTimer _stopArmTimer;
        private bool _scrollLogPending;
        private bool _inScrollToEnd;


        public MainWindow()
        {
            InitializeComponent();
            _stopArmTimer = new DispatcherTimer(TimeSpan.FromSeconds(3), DispatcherPriority.Normal,
                (_, _) => OnStopArmExpired())
            {
                IsEnabled = false
            };

            // 自绘标题栏：工具栏空白处用 BeginMoveDrag 走系统原生窗口移动（Windows 下含 Aero Snap）；
            // 按钮标记为 User，避免被装饰层命中拦截。
            foreach (var button in TitleBarBorder.GetVisualDescendants().OfType<Button>())
                WindowDecorationProperties.SetElementRole(button, WindowDecorationsElementRole.User);
            TitleBarBorder.PointerPressed += (_, e) =>
            {
                if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
                if (e.Source is Control src && src.FindAncestorOfType<Button>() != null) return;
                // 原生窗口移动自带靠边吸附（Aero Snap），无需额外轮询。
                BeginMoveDrag(e);
            };
            TitleBarBorder.DoubleTapped += (_, _) => OnToggleMaximize(null, null!);

            PropertyChanged += (_, e) =>
            {
                if (e.Property == WindowStateProperty) UpdateMaximizeGlyph();
            };
            UpdateMaximizeGlyph();
        }

        private void UpdateMaximizeGlyph()
        {
            var maximized = WindowState == WindowState.Maximized;
            MaxGlyph.Data = maximized ? AppIcons.WindowRestore : AppIcons.WindowMaximize;
            ToolTip.SetTip(MaxButton, maximized ? UiText.Instance.RestoreTip : UiText.Instance.MaximizeTip);
        }

        private void OnMinimize(object? sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

        private void OnToggleMaximize(object? sender, RoutedEventArgs e)
            => WindowState = WindowState == WindowState.Maximized
                ? WindowState.Normal : WindowState.Maximized;

        private void OnCloseWindow(object? sender, RoutedEventArgs e) => Close();

        /// <summary>DataContext 由 App 在构造之后赋值，绑定逻辑必须放到这里。</summary>
        protected override void OnDataContextChanged(EventArgs e)
        {
            base.OnDataContextChanged(e);
            if (_wired || DataContext is not MainViewModel vm) return;
            _wired = true;

            LogList.ItemsSource = vm.AgentLog.Entries;
            RebuildQuickActions(vm);
            vm.SettingsReloaded += () =>
            {
                RebuildQuickActions(vm);
                vm.AgentLog.RefreshLabels();
            };

            AgentInput.TextChanged += (_, _) => UpdateInputHeight();
            // 隧道阶段拦截 Enter，早于 TextBox 自身插入换行。
            AgentInput.AddHandler(InputElement.KeyDownEvent, OnAgentInputTunnel, RoutingStrategies.Tunnel);
            InteractionAnswer.AddHandler(InputElement.KeyDownEvent, OnAnswerInputTunnel, RoutingStrategies.Tunnel);

            _vm = vm;
            ApplyLayout(vm);
            // 窗口变窄时夹紧两侧宽度，保证中间列有足够空间，避免内容溢出被分隔条盖住。
            MainColumns.SizeChanged += (_, _) =>
            {
                if (_inLayout || _vm == null) return;
                _inLayout = true;
                try
                {
                    ClampWidths(MainColumns.Bounds.Width);
                    SetSidebar(_vm, _vm.Ui.SidebarCollapsed);
                    SetConversation(_vm, _vm.Ui.ConversationCollapsed);
                }
                finally { _inLayout = false; }
            };
            Split1.PointerReleased += (_, _) => SaveLayout(vm);
            Split2.PointerReleased += (_, _) => SaveLayout(vm);
            Closing += (_, _) => { SaveLayout(vm); vm.Dispose(); };
            vm.LogFlushed += RequestLogScrollToEnd;
            vm.BackgroundTailUpdated += () =>
                Dispatcher.UIThread.Post(() => TailScroll.ScrollToEnd(), DispatcherPriority.Render);
            LogScroll.LayoutUpdated += (_, _) =>
            {
                // 新条目/文本变化会改变 ItemsControl 高度，布局完成后再滚一次才能到真正底部。
                if (_scrollLogPending) ScrollLogToEnd(clearPending: true);
            };

            // 用 Tapped 而非 SelectionChanged：重复点击同一文件也能重新打开。
            FileTree.Tapped += (_, e) =>
            {
                if ((e.Source as Control)?.DataContext is FileTreeNode node && !node.IsDirectory)
                    vm.OpenFromTree(node.FullPath);
            };
        }

        /// <summary>日志追加后滚到底：立即一次 + 布局完成后一次，避免末行只露上半截。</summary>
        private void RequestLogScrollToEnd()
        {
            _scrollLogPending = true;
            ScrollLogToEnd(clearPending: false);
            Dispatcher.UIThread.Post(() =>
            {
                if (_scrollLogPending) ScrollLogToEnd(clearPending: true);
            }, DispatcherPriority.Render);
        }

        private void ScrollLogToEnd(bool clearPending)
        {
            if (_inScrollToEnd) return;
            _inScrollToEnd = true;
            try { LogScroll.ScrollToEnd(); }
            finally
            {
                if (clearPending) _scrollLogPending = false;
                _inScrollToEnd = false;
            }
        }

        private void RebuildQuickActions(MainViewModel vm)
        {
            QuickActionsBar.Children.Clear();
            // 会话区宽度有限，最多显示 6 个紧凑芯片；多余的配置项不显示（不引入 ⋯ 菜单）。
            foreach (var action in vm.Ui.QuickActions.Take(6))
            {
                var button = new Button
                {
                    Content = action.Label,
                    Padding = new Thickness(6, 2),
                    Margin = new Thickness(0, 0, 4, 2),
                    MinHeight = 22
                };
                button.Click += (_, _) => vm.QuickActionCommand.Execute(action).Subscribe(_ => { }, OnCommandError);
                QuickActionsBar.Children.Add(button);
            }
        }

        private void ApplyLayout(MainViewModel vm)
        {
            _vm = vm;
            var ui = vm.Ui;
            _savedSidebarWidth = ui.SidebarWidth > 0 ? ui.SidebarWidth : 240;
            _savedConversationWidth = ui.ConversationWidth > 0 ? ui.ConversationWidth : 360;
            // 两侧固定像素，中间星号列自动占满剩余空间；不再用 Star 比例反复重写列宽。
            MainColumns.ColumnDefinitions[2].Width = new GridLength(1, GridUnitType.Star);
            ClampWidths(MainColumns.Bounds.Width);
            SetSidebar(vm, ui.SidebarCollapsed);
            SetConversation(vm, ui.ConversationCollapsed);
        }

        /// <summary>
        /// 窗口变窄时按比例夹紧两侧宽度，保证中间列不低于 editorMin。
        /// 此前 MinWidth 设在子面板上，列宽不足时面板强撑溢出到分隔条下面，按钮被盖住。
        /// 现在 MinWidth 设在列定义上，且保存的宽度按可用空间夹紧，从根上避免溢出。
        /// </summary>
        private void ClampWidths(double total)
        {
            if (_vm == null || total <= 0) return;
            const double splitter = 2;
            const double editorMin = 200;
            var ui = _vm.Ui;
            var sbMin = ui.SidebarCollapsed ? 0 : 140 + splitter;
            var cvMin = ui.ConversationCollapsed ? 0 : 180 + splitter;
            var budget = Math.Max(sbMin + cvMin, total - editorMin); // 极小窗口下至少保留两侧最小宽
            var sb = ui.SidebarCollapsed ? 0 : Math.Max(sbMin, _savedSidebarWidth + splitter);
            var cv = ui.ConversationCollapsed ? 0 : Math.Max(cvMin, _savedConversationWidth + splitter);
            var overflow = sb + cv - budget;
            if (overflow <= 0) return;
            var sbReducible = Math.Max(0, sb - sbMin);
            var cvReducible = Math.Max(0, cv - cvMin);
            var reducible = sbReducible + cvReducible;
            if (reducible <= 0) return;
            var takeSb = overflow * sbReducible / reducible;
            var takeCv = overflow - takeSb;
            if (!ui.SidebarCollapsed) _savedSidebarWidth = Math.Max(140, sb - takeSb - splitter);
            if (!ui.ConversationCollapsed) _savedConversationWidth = Math.Max(180, cv - takeCv - splitter);
        }

        private void SetSidebar(MainViewModel vm, bool collapsed)
        {
            vm.Ui.SidebarCollapsed = collapsed;
            var col = MainColumns.ColumnDefinitions[0];
            col.MinWidth = collapsed ? 0 : 140;
            col.Width = new GridLength(collapsed ? 0 : _savedSidebarWidth);
            MainColumns.ColumnDefinitions[1].Width = new GridLength(collapsed ? 0 : 2);
            SidebarBorder.IsVisible = !collapsed;
        }

        private void SetConversation(MainViewModel vm, bool collapsed)
        {
            if (collapsed && !vm.Ui.ConversationCollapsed)
                _savedConversationWidth = Math.Max(180, MainColumns.ColumnDefinitions[4].Width.Value);

            vm.Ui.ConversationCollapsed = collapsed;
            var col = MainColumns.ColumnDefinitions[4];
            col.MinWidth = collapsed ? 0 : 180;
            col.Width = new GridLength(collapsed ? 0 : _savedConversationWidth);
            MainColumns.ColumnDefinitions[3].Width = new GridLength(collapsed ? 0 : 2);
            LogBorder.IsVisible = !collapsed;
        }

        private void SaveLayout(MainViewModel vm)
        {
            var ui = vm.Ui;
            if (!ui.SidebarCollapsed)
            {
                _savedSidebarWidth = Math.Max(140, MainColumns.ColumnDefinitions[0].Width.Value);
                ui.SidebarWidth = _savedSidebarWidth;
            }
            if (!ui.ConversationCollapsed)
            {
                _savedConversationWidth = Math.Max(180, MainColumns.ColumnDefinitions[4].Width.Value);
                ui.ConversationWidth = _savedConversationWidth;
            }
            vm.SaveSettings();
        }

        private void OnToggleSidebar(object? sender, RoutedEventArgs e)
        {
            var vm = (MainViewModel)DataContext!;
            SetSidebar(vm, !vm.Ui.SidebarCollapsed);
            SaveLayout(vm);
        }

        private void OnToggleConversation(object? sender, RoutedEventArgs e)
        {
            var vm = (MainViewModel)DataContext!;
            SetConversation(vm, !vm.Ui.ConversationCollapsed);
            SaveLayout(vm);
        }

        private void OnSaveDocument(object? sender, RoutedEventArgs e)
        {
            var vm = (MainViewModel)DataContext!;
            vm.CurrentDocument?.Save();
        }

        private void OnNewSession(object? sender, RoutedEventArgs e)
            => ((MainViewModel)DataContext!).NewSessionCommand.Execute().Subscribe(_ => { }, OnCommandError);

        /// <summary>三个"历史"入口共用的弹出菜单：格式统一、无当前值标记、只负责选择。</summary>
        private void OpenHistoryMenu<T>(object? sender, IEnumerable<T> items, Func<T, string> display,
            string emptyHint, Action<T> onPick)
        {
            if (sender is not Control anchor) return;
            var menu = new ContextMenu();
            var list = items.ToList();
            if (list.Count == 0)
                menu.Items.Add(new MenuItem { Header = emptyHint, IsEnabled = false });
            foreach (var entry in list)
            {
                var item = new MenuItem { Header = display(entry) };
                var picked = entry;
                item.Click += (_, _) => onPick(picked);
                menu.Items.Add(item);
            }
            menu.Open(anchor);
        }

        private void OnDocumentHistoryClick(object? sender, RoutedEventArgs e)
        {
            if (sender is not Button btn) return;
            var vm = (MainViewModel)DataContext!;
            var flyout = new MenuFlyout { Placement = PlacementMode.BottomEdgeAlignedLeft };

            void Rebuild()
            {
                var items = vm.RecentDocuments.ToList();
                if (items.Count == 0)
                {
                    flyout.Items.Clear();
                    flyout.Items.Add(new MenuItem { Header = "(no recent documents)", IsEnabled = false });
                    return;
                }
                // 固定宽度：× 按钮始终落在同一位置，可连续移除
                double maxTextWidth = 0;
                foreach (var d in items)
                {
                    var probe = new TextBlock { Text = d.Display };
                    probe.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                    maxTextWidth = Math.Max(maxTextWidth, probe.DesiredSize.Width);
                }
                var headerWidth = maxTextWidth + 56;

                flyout.Items.Clear();
                foreach (var d in items)
                {
                    var grid = new Grid { Width = headerWidth, ColumnDefinitions = new ColumnDefinitions("Auto,*") };
                    var clear = new Button
                    {
                        Content = "×",
                        Width = 20,
                        Height = 20,
                        Padding = new Thickness(0),
                        Margin = new Thickness(0, 0, 8, 0),
                        Background = Brushes.Transparent,
                        BorderThickness = new Thickness(0),
                        FontSize = 14
                    };
                    ToolTip.SetTip(clear, "Remove from recent documents");
                    clear.Click += (_, ev) =>
                    {
                        ev.Handled = true;
                        vm.RemoveRecentDocument(d.FilePath);
                        Rebuild(); // 下方条目上移，菜单保持打开，可连续移除
                    };
                    var label = new TextBlock
                    {
                        Text = d.Display,
                        VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
                        TextTrimming = TextTrimming.CharacterEllipsis
                    };
                    Grid.SetColumn(clear, 0);
                    Grid.SetColumn(label, 1);
                    grid.Children.Add(clear);
                    grid.Children.Add(label);

                    var mi = new MenuItem { Header = grid };
                    mi.Click += (_, __) => vm.SelectedHistory = d;
                    flyout.Items.Add(mi);
                }
            }

            Rebuild();
            flyout.ShowAt(btn);
        }

        private void OnSessionTitleClick(object? sender, RoutedEventArgs e)
        {
            var vm = (MainViewModel)DataContext!;
            vm.RefreshArchivedSessions();
            OpenHistoryMenu(sender, vm.ArchivedSessions, a => a.Display, "(no archived sessions)",
                a => vm.SwitchSessionCommand.Execute(a).Subscribe(_ => { }, OnCommandError));
        }

        private void OnSessionHistoryClick(object? sender, RoutedEventArgs e)
        {
            var vm = (MainViewModel)DataContext!;
            vm.RefreshSessionSnapshots();
            OpenHistoryMenu(sender, vm.SessionSnapshots, s => s.Display, "(no snapshots)",
                s => vm.RollbackCommand.Execute(s).Subscribe(_ => { }, OnCommandError));
        }

        private void OnCloseDocument(object? sender, RoutedEventArgs e)
            => ((MainViewModel)DataContext!).CloseDocument();

        private void OnApprove(object? sender, RoutedEventArgs e)
            => ((MainViewModel)DataContext!).Approve();

        private void OnApproveAlways(object? sender, RoutedEventArgs e)
            => ((MainViewModel)DataContext!).ApproveAlways();

        private void OnDeny(object? sender, RoutedEventArgs e)
            => ((MainViewModel)DataContext!).Deny();

        private void OnChoiceClick(object? sender, RoutedEventArgs e)
        {
            var choice = (sender as Button)?.Content?.ToString() ?? "";
            ((MainViewModel)DataContext!).SubmitAnswer(choice);
        }

        private void OnAnswerSend(object? sender, RoutedEventArgs e)
        {
            var vm = (MainViewModel)DataContext!;
            vm.SubmitAnswer(InteractionAnswer.Text ?? "");
            InteractionAnswer.Text = "";
        }

        /// <summary>内联回答框：Enter 发送，Shift+Enter 换行（与主输入框一致）。</summary>
        private void OnAnswerInputTunnel(object? sender, RoutedEventArgs e)
        {
            if (e is not KeyEventArgs key || key.Key != Key.Enter) return;
            if (key.KeyModifiers.HasFlag(KeyModifiers.Shift)) return;
            OnAnswerSend(sender, e);
            key.Handled = true;
        }

        private void OnSendStop(object? sender, RoutedEventArgs e)
        {
            var vm = (MainViewModel)DataContext!;
            if (vm.IsRunning)
            {
                vm.StopCommand.Execute().Subscribe(_ => { }, OnCommandError);
                return;
            }
            var text = AgentInput.Text ?? "";
            if (!string.IsNullOrWhiteSpace(text) || vm.HasPendingImages)
            {
                vm.SendNoteCommand.Execute(text).Subscribe(_ => { }, OnCommandError);
                AgentInput.Text = "";
            }
        }

        private void OnStopArmExpired()
        {
            _armedStopId = null;
            if (_armedStopButton != null) _armedStopButton.Content = "■";
            _armedStopButton = null;
            _stopArmTimer.Stop();
        }

        private void OnStopBackground(object? sender, RoutedEventArgs e)
        {
            if ((sender as Button)?.DataContext is not BackgroundJobView view) return;
            SpecMission.Core.State.AppLog.Write($"stop button click id={view.Job.Id} armed={_armedStopId == view.Job.Id}");
            if (_armedStopId != view.Job.Id)
            {
                if (_armedStopButton != null) _armedStopButton.Content = "■";
                _armedStopId = view.Job.Id;
                _armedStopButton = (Button)sender!;
                _armedStopButton.Content = CoreText.T("ui.confirm");
                _stopArmTimer.Stop();
                _stopArmTimer.Start();
                return;
            }
            ((MainViewModel)DataContext!).StopBackground(view.Job.Id);
            _armedStopId = null;
            _armedStopButton = null;
            _stopArmTimer.Stop();
        }

        private void OnToggleBackgroundTail(object? sender, RoutedEventArgs e)
        {
            if ((sender as Button)?.DataContext is BackgroundJobView view)
                SafeFireAndForget(() => ((MainViewModel)DataContext!).ToggleBackgroundTailAsync(view), OnCommandError);
        }

        private void OnSendQueuedNow(object? sender, RoutedEventArgs e)
        {
            if ((sender as Button)?.DataContext is PendingMessage item)
                ((MainViewModel)DataContext!).SendQueuedNow(item);
        }

        private void OnCancelQueued(object? sender, RoutedEventArgs e)
        {
            if ((sender as Button)?.DataContext is PendingMessage item)
                ((MainViewModel)DataContext!).CancelQueued(item);
        }

        private void OnCloseMission(object? sender, RoutedEventArgs e)
            => ((MainViewModel)DataContext!).CloseMissionCommand.Execute().Subscribe(_ => { }, OnCommandError);

        private void OnOpenConfig(object? sender, RoutedEventArgs e)
        {
            var window = new ConfigWindow();
            window.ShowDialog(this);
        }

        private void OnOpenAbout(object? sender, RoutedEventArgs e)
        {
            var window = new AboutWindow();
            window.ShowDialog(this);
        }

        private void OnRefreshFileTree(object? sender, RoutedEventArgs e)
            => ((MainViewModel)DataContext!).RefreshFileTree();

        private bool _renameHandled;

        private void BeginRenameAndFocus(MainViewModel vm, FileTreeNode? node)
        {
            if (node == null) return;
            vm.BeginRename(node);
            Dispatcher.UIThread.Post(() =>
            {
                foreach (var box in FindVisualChildren<TextBox>(FileTree))
                    if (box.DataContext is FileTreeNode n && ReferenceEquals(n, node) && box.IsVisible)
                    { box.Focus(); box.SelectAll(); break; }
            }, DispatcherPriority.Render);
        }

        private static IEnumerable<T> FindVisualChildren<T>(Avalonia.Visual visual) where T : Control
        {
            foreach (var child in visual.GetVisualChildren())
            {
                if (child is T match) yield return match;
                if (child is Avalonia.Visual v)
                    foreach (var nested in FindVisualChildren<T>(v)) yield return nested;
            }
        }

        private void OnCreateFolder(object? sender, RoutedEventArgs e)
        {
            var vm = (MainViewModel)DataContext!;
            BeginRenameAndFocus(vm, vm.CreateFolder(null));
        }

        private void OnCreateFile(object? sender, RoutedEventArgs e)
        {
            var vm = (MainViewModel)DataContext!;
            BeginRenameAndFocus(vm, vm.CreateFile(null));
        }

        private void OnRenameClick(object? sender, RoutedEventArgs e)
        {
            if ((sender as Control)?.DataContext is FileTreeNode node)
                BeginRenameAndFocus((MainViewModel)DataContext!, node);
        }

        private void OnCreateFolderInNode(object? sender, RoutedEventArgs e)
        {
            if ((sender as Control)?.DataContext is not FileTreeNode node) return;
            var vm = (MainViewModel)DataContext!;
            var parent = node.IsDirectory ? node.FullPath : Path.GetDirectoryName(node.FullPath);
            BeginRenameAndFocus(vm, vm.CreateFolder(parent));
        }

        private void OnCreateFileInNode(object? sender, RoutedEventArgs e)
        {
            if ((sender as Control)?.DataContext is not FileTreeNode node) return;
            var vm = (MainViewModel)DataContext!;
            var parent = node.IsDirectory ? node.FullPath : Path.GetDirectoryName(node.FullPath);
            BeginRenameAndFocus(vm, vm.CreateFile(parent));
        }

        /// <summary>把节点写入系统剪贴板（与资源管理器互通，右键 Copy 与 Ctrl+C 共用）。</summary>
        private async Task CopyToClipboardAsync(FileTreeNode node)
        {
            var vm = (MainViewModel)DataContext!;
            var top = TopLevel.GetTopLevel(this);
            if (top?.Clipboard == null || top.StorageProvider == null) return;
            try
            {
                IStorageItem? item = node.IsDirectory
                    ? await top.StorageProvider.TryGetFolderFromPathAsync(node.FullPath)
                    : await top.StorageProvider.TryGetFileFromPathAsync(node.FullPath);
                if (item == null) return;
                await top.Clipboard.SetFilesAsync(new IStorageItem[] { item });
                vm.SetStatus("Copied: " + node.Name);
            }
            catch (Exception ex) { vm.SetStatus("Copy failed: " + ex.Message); }
        }

        /// <summary>从系统剪贴板读取文件并粘贴到目标节点（右键 Paste 与 Ctrl+V 共用）。</summary>
        private async Task PasteFromClipboardAsync(FileTreeNode target)
        {
            var vm = (MainViewModel)DataContext!;
            var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
            if (clipboard == null) return;
            try
            {
                var items = await clipboard.TryGetFilesAsync();
                if (items == null) return;
                var paths = items.Select(i => i.TryGetLocalPath())
                    .Where(p => !string.IsNullOrEmpty(p)).Select(p => p!).ToList();
                if (paths.Count == 0) { vm.SetStatus(CoreText.T("ui.clipboardNoFiles")); return; }
                await vm.PastePathsAsync(paths, target);
            }
            catch (Exception ex) { vm.SetStatus("Paste failed: " + ex.Message); }
        }

        private void OnCopyNode(object? sender, RoutedEventArgs e)
        {
            if ((sender as Control)?.DataContext is FileTreeNode node)
                SafeFireAndForget(() => CopyToClipboardAsync(node), OnCommandError);
        }

        private void OnPasteNode(object? sender, RoutedEventArgs e)
        {
            if ((sender as Control)?.DataContext is FileTreeNode node)
                SafeFireAndForget(() => PasteFromClipboardAsync(node), OnCommandError);
        }

        /// <summary>文件树 Ctrl+C / Ctrl+V：与右键菜单走同一套系统剪贴板逻辑。</summary>
        private void OnTreeKeyDown(object? sender, KeyEventArgs e)
        {
            if (FileTree.SelectedItem is not FileTreeNode node) return;
            if (!e.KeyModifiers.HasFlag(KeyModifiers.Control)) return;
            if (e.Key == Key.C)
            {
                e.Handled = true;
                SafeFireAndForget(() => CopyToClipboardAsync(node), OnCommandError);
            }
            else if (e.Key == Key.V)
            {
                e.Handled = true;
                SafeFireAndForget(() => PasteFromClipboardAsync(node), OnCommandError);
            }
        }

        private void OnDeleteNode(object? sender, RoutedEventArgs e)
        {
            if ((sender as Control)?.DataContext is not FileTreeNode node) return;
            var vm = (MainViewModel)DataContext!;
            _ = vm.DeleteNodeAsync(node).ContinueWith(t =>
            {
                if (t.Exception != null) OnCommandError(t.Exception);
            }, TaskScheduler.Default);
        }

        private void OnNodePointerPressed(object? sender, Avalonia.Input.PointerPressedEventArgs e)
        {
            if (e.ClickCount != 2) return;
            if (sender is Control { DataContext: FileTreeNode node } && !node.IsRenaming)
                BeginRenameAndFocus((MainViewModel)DataContext!, node);
        }

        private void OnRenameKeyDown(object? sender, Avalonia.Input.KeyEventArgs e)
        {
            if (sender is not TextBox box || box.DataContext is not FileTreeNode node) return;
            if (e.Key == Avalonia.Input.Key.Enter)
            {
                _renameHandled = true;
                ((MainViewModel)DataContext!).CommitRename(node, box.Text ?? "");
                e.Handled = true;
            }
            else if (e.Key == Avalonia.Input.Key.Escape)
            {
                _renameHandled = true;
                ((MainViewModel)DataContext!).CancelRename(node);
                e.Handled = true;
            }
        }

        private void OnRenameLostFocus(object? sender, RoutedEventArgs e)
        {
            if (_renameHandled) { _renameHandled = false; return; }
            if (sender is TextBox { DataContext: FileTreeNode node } box && node.IsRenaming)
                ((MainViewModel)DataContext!).CommitRename(node, box.Text ?? "");
        }

        /// <summary>点树内非输入框区域（空白/其他节点）时提交当前重命名——失焦即确认。</summary>
        private void OnTreePointerPressed(object? sender, Avalonia.Input.PointerPressedEventArgs e)
        {
            foreach (var box in FindVisualChildren<TextBox>(FileTree))
            {
                if (box.DataContext is not FileTreeNode { IsRenaming: true } node) continue;
                // 点在输入框自身上不处理（由 LostFocus / Enter / Esc 处理）
                if (ReferenceEquals(e.Source, box) || IsDescendantOf(e.Source as Control, box)) return;
                _renameHandled = true;
                ((MainViewModel)DataContext!).CommitRename(node, box.Text ?? "");
                break;
            }
        }

        private static bool IsDescendantOf(Control? control, Control ancestor)
        {
            while (control != null)
            {
                if (ReferenceEquals(control, ancestor)) return true;
                control = control.Parent as Control;
            }
            return false;
        }

        private void OnToggleTheme(object? sender, RoutedEventArgs e)
            => ((MainViewModel)DataContext!).ToggleTheme();

        private void OnExit(object? sender, RoutedEventArgs e) => Close();

        private void OnResume(object? sender, RoutedEventArgs e)
            => SafeFireAndForget(() => ((MainViewModel)DataContext!).ResumeInterruptedAsync(), OnCommandError);

        private void OnDismissRecovery(object? sender, RoutedEventArgs e)
            => ((MainViewModel)DataContext!).DismissRecovery();

        /// <summary>命令异常的兜底：写日志与会话事件，避免未处理异常终止进程。</summary>
        private void OnCommandError(Exception ex)
        {
            Core.State.AppLog.Write("command error: " + ex);
            if (DataContext is MainViewModel vm)
            {
                vm.AgentLog.Append(new AgentEvent
                {
                    Type = AgentEventType.Error,
                    Text = CoreText.T("ui.commandFailed", ex.Message)
                });
                vm.SetStatus("Error: " + ex.Message);
            }
        }

        private static async void SafeFireAndForget(Func<Task> action, Action<Exception> onError)
        {
            try { await action().ConfigureAwait(false); }
            catch (Exception ex) { onError(ex); }
        }

        private void OnCompactRule(object? sender, RoutedEventArgs e)
            => SafeFireAndForget(() => ((MainViewModel)DataContext!).CompactNowAsync(false), OnCommandError);

        private void OnCompactModel(object? sender, RoutedEventArgs e)
            => SafeFireAndForget(() => ((MainViewModel)DataContext!).CompactNowAsync(true), OnCommandError);

        /// <summary>用同宽 TextBlock 测量换行后高度，稳定地自动增高（最多约 8 行）。</summary>
        private void UpdateInputHeight()
        {
            var width = Math.Max(80, AgentInput.Bounds.Width - 12);
            _measureBlock ??= new TextBlock { TextWrapping = TextWrapping.Wrap };
            _measureBlock.Text = string.IsNullOrEmpty(AgentInput.Text) ? " " : AgentInput.Text;
            _measureBlock.FontFamily = AgentInput.FontFamily;
            _measureBlock.FontSize = AgentInput.FontSize;
            _measureBlock.Width = width;
            _measureBlock.Measure(new Size(width, double.PositiveInfinity));
            AgentInput.Height = Math.Max(24, Math.Min(160, _measureBlock.DesiredSize.Height + 12));
            // 不要在这里改 CaretIndex：中间插入字符时会被强制移到末尾。输入框自身会在输入时滚动光标。
        }

        private void OnRemoveImage(object? sender, RoutedEventArgs e)
        {
            if (sender is Button btn && btn.DataContext is PendingImage img)
                ((MainViewModel)DataContext!).RemovePendingImage(img);
        }

        /// <summary>📎 选图：支持一次选多张，交给 VM 做格式/大小校验与缩略图生成。</summary>
        private async void OnPickImage(object? sender, RoutedEventArgs e)
        {
            var vm = (MainViewModel)DataContext!;
            if (!vm.SupportsImageInput) return;
            try
            {
                var storage = TopLevel.GetTopLevel(this)?.StorageProvider;
                if (storage == null) return;
                var files = await storage.OpenFilePickerAsync(new FilePickerOpenOptions
                {
                    Title = "Select image",
                    AllowMultiple = true,
                    FileTypeFilter = new[]
                    {
                        new FilePickerFileType("Images")
                        {
                            Patterns = new[] { "*.png", "*.jpg", "*.jpeg", "*.gif", "*.webp" }
                        }
                    }
                });
                foreach (var file in files)
                {
                    var path = file.TryGetLocalPath();
                    if (path != null) vm.AttachImageFromFile(path);
                }
            }
            catch (Exception ex)
            {
                vm.SetStatus("Cannot select image: " + ex.Message);
            }
        }

        /// <summary>
        /// 统一拦截粘贴（Ctrl+V、右键菜单「粘贴」、中键粘贴都走此事件）：
        /// 剪贴板里有图片则附加图片并阻止 TextBox 插入文本；否则走原生文本粘贴。
        /// </summary>
        private async void OnPastingFromClipboard(object? sender, RoutedEventArgs e)
        {
            if (e is not PastingFromClipboardEventArgs args) return;
            var vm = (MainViewModel)DataContext!;
            if (!vm.SupportsImageInput || args.Clipboard == null) return;
            try
            {
                var bitmap = await args.Clipboard.TryGetBitmapAsync();
                if (bitmap == null) return;
                using var ms = new MemoryStream();
                bitmap.Save(ms, new PngBitmapEncoderOptions());
                vm.AttachImageBytes(ms.ToArray(), "image/png");
                e.Handled = true; // 已作为图片处理，不再插入文本
            }
            catch { /* 剪贴板异常时回退到原生文本粘贴 */ }
        }

        private void OnAgentInputTunnel(object? sender, RoutedEventArgs e)
        {
            if (e is not KeyEventArgs key || key.Key != Key.Enter) return;
            if (key.KeyModifiers.HasFlag(KeyModifiers.Shift)) return; // Shift+Enter 插入换行
            var vm = (MainViewModel)DataContext!;
            var text = AgentInput.Text ?? "";
            if (!string.IsNullOrWhiteSpace(text) || vm.HasPendingImages)
            {
                if (key.KeyModifiers.HasFlag(KeyModifiers.Control))
                    SafeFireAndForget(() => vm.SendSteerAsync(text), OnCommandError);
                else
                    vm.SendNoteCommand.Execute(text).Subscribe(_ => { }, OnCommandError);
                AgentInput.Text = "";
            }
            key.Handled = true;
        }

        private void OnNewMission(object? sender, RoutedEventArgs e)
            => ((MainViewModel)DataContext!).CreateNewCommand.Execute().Subscribe(_ => { }, OnCommandError);

        private void OnHistory(object? sender, RoutedEventArgs e)
        {
            if (sender is not Button btn) return;
            var vm = (MainViewModel)DataContext!;
            var flyout = new MenuFlyout { Placement = PlacementMode.BottomEdgeAlignedLeft };

            void Rebuild()
            {
                var recent = vm.GetRecentMissions(10);
                if (recent.Count == 0)
                {
                    flyout.Items.Clear();
                    flyout.Items.Add(new MenuItem { Header = "(no recent missions)", IsEnabled = false });
                    return;
                }
                // 固定菜单宽度：按最长路径测量，删除条目后宽度/位置不变，× 始终落在同一横坐标
                double maxTextWidth = 0;
                foreach (var item in recent)
                {
                    var probe = new TextBlock { Text = item.Display };
                    probe.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                    maxTextWidth = Math.Max(maxTextWidth, probe.DesiredSize.Width);
                }
                var headerWidth = maxTextWidth + 56; // × 按钮 + 间距 + 内边距，固定表头宽度即固定菜单宽度

                flyout.Items.Clear();
                foreach (var item in recent)
                {
                    var grid = new Grid { Width = headerWidth, ColumnDefinitions = new ColumnDefinitions("Auto,*") };
                    var clear = new Button
                    {
                        Content = "×",
                        Width = 20,
                        Height = 20,
                        Padding = new Thickness(0),
                        Margin = new Thickness(0, 0, 8, 0),
                        Background = Brushes.Transparent,
                        BorderThickness = new Thickness(0),
                        FontSize = 14
                    };
                    ToolTip.SetTip(clear, "Remove from recent");
                    clear.Click += (_, ev) =>
                    {
                        ev.Handled = true; // 不触发 MenuItem 的打开任务
                        vm.HideRecentMission(item.Id);
                        Rebuild(); // 下方条目上移，菜单保持同一位置/宽度，可连续点击
                    };
                    var label = new TextBlock
                    {
                        Text = item.Display,
                        VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
                        TextTrimming = TextTrimming.CharacterEllipsis
                    };
                    Grid.SetColumn(clear, 0);
                    Grid.SetColumn(label, 1);
                    grid.Children.Add(clear);
                    grid.Children.Add(label);

                    var mi = new MenuItem { Header = grid };
                    mi.Click += (_, __) => vm.OpenRecentMission(item);
                    flyout.Items.Add(mi);
                }
            }

            Rebuild();
            flyout.ShowAt(btn);
        }
    }
}
