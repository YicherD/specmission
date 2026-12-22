using Avalonia.Controls;
using Avalonia.Interactivity;

namespace SpecMission.UI.Views
{
    /// <summary>用户主动操作的确认对话框（删除文件、切换会话等），与会话区内联审批区分开。</summary>
    public partial class ConfirmWindow : Window
    {
        public ConfirmWindow() { InitializeComponent(); }

        public ConfirmWindow(string message, string yes, string no)
        {
            InitializeComponent();
            MessageText.Text = message;
            YesButton.Content = yes;
            NoButton.Content = no;
        }

        private void OnYes(object? sender, RoutedEventArgs e) => Close(true);
        private void OnNo(object? sender, RoutedEventArgs e) => Close(false);
    }
}
