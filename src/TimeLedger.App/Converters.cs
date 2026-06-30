using System.Globalization;
using System.Windows;
using System.Windows.Data;

namespace TimeLedger.App;

/// <summary>bool → Visibility;Invert=True 时取反。null 视为 false。</summary>
public sealed class BoolToVisibilityConverter : IValueConverter
{
    public bool Invert { get; set; }

    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        var b = value is bool x && x;
        if (Invert) b = !b;
        return b ? Visibility.Visible : Visibility.Collapsed;
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        => throw new NotSupportedException();
}

/// <summary>
/// [fraction(0..1), trackWidth] → 像素。ConverterParameter:
///   "offset:-10" 在结果上加偏移(标签居中用);"min:2" 取至少 2px(极短段可见)。
/// 时间轴段落/刻度自适应轨道宽度,默认窗口即可看全 24 小时。
/// </summary>
public sealed class FractionToPixelConverter : IMultiValueConverter
{
    public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture)
    {
        if (values.Length < 2 || values[0] is not double frac || values[1] is not double width)
            return 0d;
        var px = frac * width;
        var p = parameter as string;
        if (!string.IsNullOrEmpty(p))
        {
            if (p.StartsWith("offset:", StringComparison.Ordinal) &&
                double.TryParse(p.AsSpan(7), NumberStyles.Float, CultureInfo.InvariantCulture, out var off))
                px += off;
            else if (p.StartsWith("min:", StringComparison.Ordinal) &&
                double.TryParse(p.AsSpan(4), NumberStyles.Float, CultureInfo.InvariantCulture, out var min))
                px = Math.Max(px, min);
        }
        return px < 0 ? 0d : px;
    }

    public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture)
        => throw new NotSupportedException();
}

