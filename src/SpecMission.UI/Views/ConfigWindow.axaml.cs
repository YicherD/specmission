using Avalonia.Controls;
using Avalonia.Interactivity;
using SpecMission.Core.State;

namespace SpecMission.UI.Views
{
    public partial class ConfigWindow : Window
    {
        public ConfigWindow()
        {
            InitializeComponent();
            Editor.Text = AppSettings.ReadRaw();
        }

        private void OnSave(object? sender, RoutedEventArgs e)
        {
            try
            {
                AppSettings.WriteRaw(Editor.Text ?? "");
                Close(true);
            }
            catch (System.Exception ex)
            {
                ErrorText.Text = ex.Message;
            }
        }

        private void OnCancel(object? sender, RoutedEventArgs e) => Close(false);
    }
}
