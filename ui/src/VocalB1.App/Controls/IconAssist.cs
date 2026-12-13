using System.Windows;
using System.Windows.Media;

namespace VocalB1.App.Controls;

/// <summary>
/// Attached outline icon for buttons. The shared button template draws the geometry before the text,
/// so a button reads as "icon first, label in whatever space is left".
/// </summary>
public static class IconAssist
{
    public static readonly DependencyProperty IconProperty = DependencyProperty.RegisterAttached(
        "Icon", typeof(Geometry), typeof(IconAssist),
        new FrameworkPropertyMetadata(null));

    /// <summary>Optional icon edge length; the template falls back to 14 when unset.</summary>
    public static readonly DependencyProperty SizeProperty = DependencyProperty.RegisterAttached(
        "Size", typeof(double), typeof(IconAssist),
        new FrameworkPropertyMetadata(14.0));

    public static Geometry? GetIcon(DependencyObject element) =>
        (Geometry?)element.GetValue(IconProperty);

    public static void SetIcon(DependencyObject element, Geometry? value) =>
        element.SetValue(IconProperty, value);

    public static double GetSize(DependencyObject element) =>
        (double)element.GetValue(SizeProperty);

    public static void SetSize(DependencyObject element, double value) =>
        element.SetValue(SizeProperty, value);
}
