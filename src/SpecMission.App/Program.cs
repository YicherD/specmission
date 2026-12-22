using System;
using System.IO;
using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using SpecMission.Core.Mission;
using SpecMission.UI.ViewModels;
using SpecMission.UI.Views;

namespace SpecMission.App
{
    public class Program
    {
        [STAThread]
        public static void Main(string[] args)
        {
            // 单文件应用每次启动都会往 %TEMP%\.net\SpecMission 解压一份原生库（约 21MB），
            // 且 .NET 不会自动清理——启动时清掉过期目录，避免长期膨胀。
            SpecMission.Core.State.TempCleanup.CleanupOldBundles("SpecMission", TimeSpan.FromHours(2));
            BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
        }

        public static AppBuilder BuildAvaloniaApp()
        {
            return AppBuilder.Configure<SpecMission.UI.App>()
                .UsePlatformDetect()
                .LogToTrace();
        }
    }
}
