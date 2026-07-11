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

/// <summary>比较两个绑定值是否相等,返回 bool(用于 DataTrigger 高亮)。</summary>
public sealed class MultiEqualsConverter : IMultiValueConverter
{
    public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture)
        => values.Length >= 2 && string.Equals(values[0] as string, values[1] as string, StringComparison.Ordinal);

    public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture)
        => throw new NotSupportedException();
}

/// <summary>
/// 侧栏导航项外观:比较 [当前导航键, 本项导航键],相等即"选中"。
/// ConverterParameter 决定返回什么:bg=背景刷,fg=前景刷,weight=字重。
/// </summary>
public sealed class NavSelectedConverter : IMultiValueConverter
{
    private static readonly System.Windows.Media.Brush SelBg = Freeze("#2563EB");
    private static readonly System.Windows.Media.Brush SelFg = System.Windows.Media.Brushes.White;
    private static readonly System.Windows.Media.Brush NormalFg = Freeze("#CBD5E1");

    private static System.Windows.Media.Brush Freeze(string hex)
    {
        var b = new System.Windows.Media.SolidColorBrush(
            (System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(hex));
        b.Freeze();
        return b;
    }

    public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture)
    {
        var selected = values.Length >= 2
            && string.Equals(values[0] as string, values[1] as string, StringComparison.Ordinal);
        return (parameter as string) switch
        {
            "fg" => selected ? SelFg : NormalFg,
            "weight" => selected ? FontWeights.SemiBold : FontWeights.Normal,
            _ => selected ? SelBg : System.Windows.Media.Brushes.Transparent,
        };
    }

    public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture)
        => throw new NotSupportedException();
}

