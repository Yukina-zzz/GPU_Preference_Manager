using System.Globalization;
using System.Windows;
using System.Windows.Data;
using GpuPreferenceManager.Core.History;

namespace GpuPreferenceManager.App.Converters;

public sealed class InverseBooleanToVisibilityConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is true ? Visibility.Collapsed : Visibility.Visible;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

public sealed class NullToVisibilityConverter : IValueConverter
{
    public bool Invert { get; set; }

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        bool isNull = value is null || (value is string text && string.IsNullOrWhiteSpace(text));
        bool visible = Invert ? !isNull : isNull;
        return visible ? Visibility.Visible : Visibility.Collapsed;
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

public sealed class IntPositiveToVisibilityConverter : IValueConverter
{
    public bool Invert { get; set; }

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        bool positive = value is int count && count > 0;
        bool visible = Invert ? !positive : positive;
        return visible ? Visibility.Visible : Visibility.Collapsed;
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

public sealed class UtcToLocalTimeStringConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is DateTimeOffset utc
            ? utc.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.CurrentCulture)
            : "—";

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

public sealed class HistoryStatusDisplayConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) => value switch
    {
        TransactionStatus.Applied => "已应用",
        TransactionStatus.RolledBack => "已回滚",
        TransactionStatus.PartiallyApplied => "部分应用",
        TransactionStatus.Failed => "失败",
        TransactionStatus.Pending => "进行中",
        TransactionStatus.Superseded => "已替代",
        _ => value?.ToString() ?? "未知",
    };

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

public sealed class HistoryOperationDisplayConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        if (value is not string operation || string.IsNullOrWhiteSpace(operation))
        {
            return "未知操作";
        }

        return operation switch
        {
            "ApplyPreference" => "设置 GPU 偏好",
            "SpecificAdapter" => "指定特定显卡",
            "GenericPowerSaving" => "设为通用节能",
            "GenericHighPerformance" => "设为通用高性能",
            "WindowsDecides" => "清除偏好",
            "Undo" => "撤销事务",
            "RollbackTo" => "回滚至节点",
            "RestoreBaseline" => "恢复初始状态",
            _ => operation,
        };
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

public sealed class RegistryValueSummaryConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        if (value is not RegistryValueState state)
        {
            return "—";
        }

        if (!state.Exists || string.IsNullOrWhiteSpace(state.StringValue))
        {
            return "（无规则 / Windows 决定）";
        }

        return state.StringValue;
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

public sealed class IntEqualsConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        if (value is int current && parameter is not null
            && int.TryParse(parameter.ToString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int expected))
        {
            return current == expected;
        }

        return false;
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        if (value is true && parameter is not null
            && int.TryParse(parameter.ToString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int expected))
        {
            return expected;
        }

        return Binding.DoNothing;
    }
}
