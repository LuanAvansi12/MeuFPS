using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace MeuFPS.Components;

/// <summary>
/// Ícone vetorial leve em uma grade óptica de 24 x 24.
/// Mantém o mesmo peso visual em navegação, botões, cartões e diálogos.
/// </summary>
public sealed class ThinIcon : Control
{
    private const double DesignSize = 24d;

    public static readonly DependencyProperty KindProperty = DependencyProperty.Register(
        nameof(Kind), typeof(string), typeof(ThinIcon),
        new FrameworkPropertyMetadata("Info", FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty StrokeThicknessProperty = DependencyProperty.Register(
        nameof(StrokeThickness), typeof(double), typeof(ThinIcon),
        new FrameworkPropertyMetadata(1.5d, FrameworkPropertyMetadataOptions.AffectsRender));

    private static readonly IReadOnlyDictionary<string, Geometry> Icons = BuildIcons();

    public string Kind
    {
        get => (string)GetValue(KindProperty);
        set => SetValue(KindProperty, value);
    }

    public double StrokeThickness
    {
        get => (double)GetValue(StrokeThicknessProperty);
        set => SetValue(StrokeThicknessProperty, value);
    }

    public ThinIcon()
    {
        Focusable = false;
        IsHitTestVisible = false;
        SnapsToDevicePixels = true;
    }

    protected override Size MeasureOverride(Size constraint)
    {
        var width = double.IsNaN(Width) ? 18d : Width;
        var height = double.IsNaN(Height) ? 18d : Height;
        return new Size(width, height);
    }

    protected override void OnRender(DrawingContext drawingContext)
    {
        base.OnRender(drawingContext);
        if (ActualWidth <= 0 || ActualHeight <= 0)
            return;

        var geometry = Resolve(Kind);
        var inset = Math.Max(StrokeThickness, 1d);
        var scale = Math.Min((ActualWidth - inset * 2) / DesignSize, (ActualHeight - inset * 2) / DesignSize);
        if (scale <= 0)
            return;

        var offsetX = (ActualWidth - DesignSize * scale) / 2d;
        var offsetY = (ActualHeight - DesignSize * scale) / 2d;
        var pen = new Pen(Foreground, StrokeThickness)
        {
            StartLineCap = PenLineCap.Round,
            EndLineCap = PenLineCap.Round,
            LineJoin = PenLineJoin.Round
        };

        drawingContext.PushTransform(new TranslateTransform(offsetX, offsetY));
        drawingContext.PushTransform(new ScaleTransform(scale, scale));
        drawingContext.DrawGeometry(null, pen, geometry);
        drawingContext.Pop();
        drawingContext.Pop();
    }

    private static Geometry Resolve(string? kind)
    {
        if (!string.IsNullOrWhiteSpace(kind) && Icons.TryGetValue(kind, out var geometry))
            return geometry;
        return Icons["Info"];
    }

    private static IReadOnlyDictionary<string, Geometry> BuildIcons()
    {
        var icons = new Dictionary<string, Geometry>(StringComparer.OrdinalIgnoreCase);
        Add(icons, "ChevronDown", "M6,9 L12,15 L18,9");
        Add(icons, "ChevronUp", "M6,15 L12,9 L18,15");
        Add(icons, "Minimize", "M5,12 L19,12");
        Add(icons, "Maximize", "M5,5 L19,5 L19,19 L5,19 Z");
        Add(icons, "Restore", "M8,5 L19,5 L19,16 M5,8 L16,8 L16,19 L5,19 Z");
        Add(icons, "Close", "M6,6 L18,18 M18,6 L6,18");
        Add(icons, "Settings", "M4,7 L8,7 M12,7 L20,7 M8,4 L8,10 M4,17 L13,17 M17,17 L20,17 M16,14 L16,20");
        Add(icons, "Lock", "M7,10 L7,7 A5,5 0 0 1 17,7 L17,10 M5,10 L19,10 L19,21 L5,21 Z M12,14 L12,17");
        Add(icons, "Activity", "M3,18 L7,14 L11,17 L16,8 L21,12 M3,4 L3,21 L21,21");
        Add(icons, "Trash", "M4,7 L20,7 M9,7 L9,4 L15,4 L15,7 M6,7 L7,21 L17,21 L18,7 M10,11 L10,17 M14,11 L14,17");
        Add(icons, "History", "M3,12 A9,9 0 1 0 6,5 M3,4 L3,10 L9,10 M12,7 L12,12 L16,14");
        Add(icons, "Check", "M4,12 L9,17 L20,6");
        Add(icons, "Info", "M12,10 L12,17 M12,7 L12.01,7");
        Add(icons, "Refresh", "M20,11 A8,8 0 1 0 18,17 M20,11 L20,5 M20,11 L14,11");
        Add(icons, "Undo", "M9,7 L4,7 L4,2 M4,7 A9,9 0 1 1 6,18");
        Add(icons, "Search", "M11,4 A7,7 0 1 0 11,18 A7,7 0 1 0 11,4 M16,16 L21,21");
        Add(icons, "Copy", "M9,9 L20,9 L20,20 L9,20 Z M15,9 L15,4 L4,4 L4,15 L9,15");
        Add(icons, "Folder", "M3,7 L10,7 L12,9 L21,9 L21,19 L3,19 Z M3,7 L3,5 L9,5 L11,7");
        Add(icons, "Bolt", "M13,2 L4,14 L10,14 L7,22 L20,9 L13,9 Z");
        Add(icons, "Gamepad", "M7,9 L17,9 A5,5 0 0 1 21,14 L20,18 A2,2 0 0 1 17,18 L15,16 L9,16 L7,18 A2,2 0 0 1 4,18 L3,14 A5,5 0 0 1 7,9 M7,12 L11,12 M9,10 L9,14 M16,12 L16.01,12 M18,14 L18.01,14");
        Add(icons, "Camera", "M4,8 L8,8 L10,5 L14,5 L16,8 L20,8 L20,19 L4,19 Z M12,10 A3.5,3.5 0 1 0 12,17 A3.5,3.5 0 1 0 12,10");
        Add(icons, "Monitor", "M3,5 L21,5 L21,17 L3,17 Z M9,21 L15,21 M12,17 L12,21");
        Add(icons, "Video", "M3,7 L15,7 L15,17 L3,17 Z M15,10 L21,7 L21,17 L15,14");
        Add(icons, "HardDrive", "M4,5 L20,5 L20,19 L4,19 Z M4,14 L20,14 M8,17 L8.01,17 M12,17 L12.01,17");
        Add(icons, "Alert", "M12,3 L22,20 L2,20 Z M12,9 L12,14 M12,17 L12.01,17");
        Add(icons, "File", "M6,3 L15,3 L20,8 L20,21 L6,21 Z M15,3 L15,8 L20,8 M9,13 L17,13 M9,17 L17,17");
        Add(icons, "Download", "M12,3 L12,15 M7,10 L12,15 L17,10 M4,20 L20,20");
        Add(icons, "Globe", "M12,3 A9,9 0 1 0 12,21 A9,9 0 1 0 12,3 M3,12 L21,12 M12,3 A14,14 0 0 1 12,21 M12,3 A14,14 0 0 0 12,21");
        Add(icons, "Bars", "M5,20 V12 M10,20 V7 M15,20 V4 M20,20 V9");
        Add(icons, "Processor", "M6,6 H18 V18 H6 Z M9,9 H15 V15 H9 Z M9,3 V6 M15,3 V6 M9,18 V21 M15,18 V21 M3,9 H6 M3,15 H6 M18,9 H21 M18,15 H21");
        Add(icons, "GraphicsCard", "M3,6 H21 V17 H3 Z M7,17 V20 M17,17 V20 M11,11 A2,2 0 1 0 7,11 A2,2 0 1 0 11,11 M17,11 A2,2 0 1 0 13,11 A2,2 0 1 0 17,11");
        Add(icons, "Memory", "M3,6 H21 V15 H3 Z M7,9 V12 M12,9 V12 M17,9 V12 M6,15 V19 M10,15 V19 M14,15 V19 M18,15 V19");
        Add(icons, "Shield", "M12,3 L20,6 L20,12 A10,10 0 0 1 12,21 A10,10 0 0 1 4,12 L4,6 Z M8,12 L11,15 L16,9");

        Alias(icons, "\uE70D", "ChevronDown"); Alias(icons, "\uE70E", "ChevronUp");
        Alias(icons, "\uE921", "Minimize"); Alias(icons, "\uE922", "Maximize"); Alias(icons, "\uE923", "Restore");
        Alias(icons, "\uE8BB", "Close"); Alias(icons, "\uE713", "Settings"); Alias(icons, "\uE72E", "Shield");
        Alias(icons, "\uE9D2", "Activity"); Alias(icons, "\uE74D", "Trash"); Alias(icons, "\uE81C", "History");
        Alias(icons, "\uE73E", "Check"); Alias(icons, "\uE946", "Info"); Alias(icons, "\uE72C", "Refresh");
        Alias(icons, "\uE777", "Undo"); Alias(icons, "\uE721", "Search"); Alias(icons, "\uE8C8", "Copy");
        Alias(icons, "\uE8E5", "Folder"); Alias(icons, "\uE945", "Bolt"); Alias(icons, "\uE7FC", "Gamepad");
        Alias(icons, "\uE722", "Camera"); Alias(icons, "\uE7F4", "Monitor"); Alias(icons, "\uE714", "Video");
        Alias(icons, "\uE770", "HardDrive"); Alias(icons, "\uE7BA", "Alert"); Alias(icons, "\uE8A5", "File");
        Alias(icons, "\uE896", "Download"); Alias(icons, "\uE774", "Globe"); Alias(icons, "\uE7F1", "Settings");
        return icons;
    }

    private static void Add(IDictionary<string, Geometry> icons, string name, string data)
    {
        var geometry = Geometry.Parse(data);
        geometry.Freeze();
        icons[name] = geometry;
    }

    private static void Alias(IDictionary<string, Geometry> icons, string alias, string target) => icons[alias] = icons[target];
}
