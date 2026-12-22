using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using System;
using Avalonia.Threading;
using Avalonia.Markup.Xaml;
using SpecMission.Core.State;
using SpecMission.UI.Highlighting;
using SpecMission.UI.Localization;
using SpecMission.UI.ViewModels;
using SpecMission.UI.Views;

namespace SpecMission.UI
{
    public partial class App : Application
    {
        public override void Initialize()
        {
            AvaloniaXamlLoader.Load(this);
        }

        /// <summary>主题已切换的通知：自绘画刷、代码高亮编辑器等据此重建。</summary>
        public static event Action? ThemeChanged;

        /// <summary>按配置切换 Fluent 主题与自绘区域配色（Light 由 ThemeDictionaries 覆盖）。</summary>
        internal static void ApplyTheme(string theme)
        {
            var light = string.Equals(theme, "Light", StringComparison.OrdinalIgnoreCase);
            if (Current != null)
                Current.RequestedThemeVariant = light
                    ? Avalonia.Styling.ThemeVariant.Light
                    : Avalonia.Styling.ThemeVariant.Dark;
            ThemeChanged?.Invoke();
        }

        public override void OnFrameworkInitializationCompleted()
        {
            // 兜底：任何未处理异常都写进 debug.log，避免静默退出无法排查。
            AppDomain.CurrentDomain.UnhandledException += (_, e) =>
                AppLog.Write("UNHANDLED: " + e.ExceptionObject);
            Dispatcher.UIThread.UnhandledException += (_, e) =>
            {
                AppLog.Write("UNHANDLED (UI): " + e.Exception);
                e.Handled = true; // 不让单个 UI 事件异常终止整个进程
            };

            var settings = AppSettings.Load();
            UiText.Instance.SetLanguage(settings.Ui.Language);
            Core.State.CoreText.Localizer = key => UiText.Instance.GetForCore(key);
            ApplyTheme(settings.Ui.Theme);
            AppSettings.ConfigChanged += () => ApplyTheme(AppSettings.Load().Ui.Theme);
            CodeHighlight.WarmUp();
            if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
            {
                var vm = new MainViewModel();
                desktop.MainWindow = new MainWindow
                {
                    DataContext = vm
                };
                // 命令行支持：SpecMission.exe <missionId> / --mission <id> / --mission=<id>
                var missionId = ParseMissionArg(desktop.Args);
                if (missionId != null)
                {
                    try { vm.OpenMissionById(missionId); }
                    catch (Exception ex) { AppLog.Write("CLI open mission failed: " + ex.Message); }
                }
                desktop.Exit += (_, _) => { /* cleanup */ };
            }

            base.OnFrameworkInitializationCompleted();
        }

        /// <summary>
        /// 从命令行参数解析任务 id。必须严格匹配 m-&lt;8位日期&gt;-&lt;32位十六进制&gt;，
        /// 拒绝任何路径分隔符/相对路径，避免通过 --mission 读到任意 meta.json。
        /// </summary>
        private static string? ParseMissionArg(string[]? args)
        {
            if (args == null || args.Length == 0) return null;
            string? candidate = null;
            for (var i = 0; i < args.Length; i++)
            {
                var a = args[i];
                if (a.Equals("--mission", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
                    candidate = args[i + 1];
                else if (a.StartsWith("--mission=", StringComparison.OrdinalIgnoreCase))
                    candidate = a["--mission=".Length..];
                else if (a.StartsWith("m-", StringComparison.OrdinalIgnoreCase))
                    candidate = a;
                if (candidate != null) break;
            }
            return IsValidMissionId(candidate) ? candidate : null;
        }

        private static bool IsValidMissionId(string? id)
            => id != null && System.Text.RegularExpressions.Regex.IsMatch(
                id, @"^m-\d{8}-[0-9a-fA-F]{32}$");
    }
}
