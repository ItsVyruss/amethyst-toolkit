using System.Windows;

namespace Amethyst.App;

/// <summary>Layout state of the window shell that templates can react to.</summary>
public static class Shell
{
    /// <summary>Set on the sidebar when it is collapsed to icons; inherited by everything inside it.</summary>
    public static readonly DependencyProperty CompactProperty = DependencyProperty.RegisterAttached(
        "Compact", typeof(bool), typeof(Shell), new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.Inherits));

    public static void SetCompact(DependencyObject d, bool value) => d.SetValue(CompactProperty, value);
    public static bool GetCompact(DependencyObject d) => (bool)d.GetValue(CompactProperty);
}
