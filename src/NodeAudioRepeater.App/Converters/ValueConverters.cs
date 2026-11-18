using System;
using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;
using NodeAudioRepeater.Core.Graph;
using NodeAudioRepeater.Core.Models;

namespace NodeAudioRepeater.App.Converters;

public sealed class NodeTypeToColorConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        if (value is AudioNodeType nodeType)
        {
            return nodeType switch
            {
                AudioNodeType.InputDevice => new SolidColorBrush((Color)ColorConverter.ConvertFromString("#00D2FF")),
                AudioNodeType.OutputDevice => new SolidColorBrush((Color)ColorConverter.ConvertFromString("#10B981")),
                AudioNodeType.Mixer => new SolidColorBrush((Color)ColorConverter.ConvertFromString("#A855F7")),
                _ => new SolidColorBrush((Color)ColorConverter.ConvertFromString("#3B82F6"))
            };
        }
        return new SolidColorBrush(Colors.Gray);
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotImplementedException();
}

public sealed class NodeTypeToBadgeTextConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        if (value is AudioNodeType nodeType)
        {
            return nodeType switch
            {
                AudioNodeType.InputDevice => "ВХОД",
                AudioNodeType.OutputDevice => "ВЫХОД",
                AudioNodeType.Mixer => "ПОВТОРИТЕЛЬ",
                _ => "УЗЕЛ"
            };
        }
        return "УЗЕЛ";
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotImplementedException();
}

public sealed class QualityModeToDisplayConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        if (value is QualityMode mode)
        {
            return mode switch
            {
                QualityMode.Manual => "Вручную (Manual)",
                QualityMode.AutoWorstSource => "Авто (Worst Source)",
                QualityMode.AutoBestSource => "Авто (Best Source)",
                _ => mode.ToString()
            };
        }
        return value?.ToString() ?? string.Empty;
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotImplementedException();
}

public sealed class InverseBooleanToVisibilityConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        bool b = value is bool flag && flag;
        return b ? Visibility.Collapsed : Visibility.Visible;
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotImplementedException();
}