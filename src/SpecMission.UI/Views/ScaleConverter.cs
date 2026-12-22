using Avalonia.Data.Converters;
using System;
using System.Globalization;

namespace SpecMission.UI.Views
{
    /// <summary>把 config 的 textScale 乘以基准尺寸，统一驱动字号/控件高度。</summary>
    public class ScaleConverter : IValueConverter
    {
        public static readonly ScaleConverter Instance = new();

        public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
        {
            var scale = value is double d && d > 0 ? d : 1.0;
            var baseSize = parameter is double b ? b : 12.0;
            return Math.Max(8, baseSize * scale);
        }

        public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
            => throw new NotSupportedException();
    }
}
