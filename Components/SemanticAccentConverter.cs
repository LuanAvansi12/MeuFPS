using System.Globalization;
using System.Windows;
using System.Windows.Data;

namespace MeuFPS.Components;

internal sealed class SemanticAccentConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        // Map the status colors exposed by the existing models to the current theme.
        var brush = value switch
        {
            "#63B79A" => "SuccessBrush",
            "#E28C7A" => "DangerBrush",
            "#D8B66A" or "#FFD479" => "WarningBrush",
            "#91A8B5" => "MutedBrush",
            _ => "AccentBrush"
        };
        if (Equals(parameter, "Outline"))
        {
            brush = brush switch
            {
                "SuccessBrush" => "BadgeSuccessOutlineBrush",
                "WarningBrush" => "BadgeWarningOutlineBrush",
                "DangerBrush" => "BadgeDangerOutlineBrush",
                _ => "VioletEdgeBrush"
            };
        }
        return Application.Current.FindResource(brush);
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        Binding.DoNothing;
}
