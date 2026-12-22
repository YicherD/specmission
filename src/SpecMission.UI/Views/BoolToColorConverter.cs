using Avalonia;
using Avalonia.Controls;
using Avalonia.Data.Converters;
using System;

namespace SpecMission.UI.Views
{
    /// <summary>
    /// 把 bool 转颜色（agent 运行时显示绿色点，空闲灰色）。
    /// </summary>
    public class BoolToColorConverter : IValueConverter
    {
        public static readonly BoolToColorConverter Instance = new();

        public object Convert(object? value, Type targetType, object? parameter, System.Globalization.CultureInfo culture)
        {
            if (value is bool b)
            {
                return b ? Avalonia.Media.Color.FromRgb(0x4E, 0xC9, 0x4E) : Avalonia.Media.Color.FromRgb(0x88, 0x88, 0x88);
            }
            return Avalonia.Media.Color.FromRgb(0x88, 0x88, 0x88);
        }

        public object ConvertBack(object? value, Type targetType, object? parameter, System.Globalization.CultureInfo culture)
        {
            throw new NotSupportedException();
        }
    }
}
