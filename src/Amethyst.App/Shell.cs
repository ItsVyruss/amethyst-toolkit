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

    /// <summary>Set on a folded sidebar category that holds the page that is open.</summary>
    public static readonly DependencyProperty CurrentProperty = DependencyProperty.RegisterAttached(
        "Current", typeof(bool), typeof(Shell), new PropertyMetadata(false));

    public static void SetCurrent(DependencyObject d, bool value) => d.SetValue(CurrentProperty, value);
    public static bool GetCurrent(DependencyObject d) => (bool)d.GetValue(CurrentProperty);

    /// <summary>A short count or label shown at the right of a navigation item (null hides it).</summary>
    public static readonly DependencyProperty BadgeProperty = DependencyProperty.RegisterAttached(
        "Badge", typeof(string), typeof(Shell), new PropertyMetadata(null, (d, e) => d.SetValue(HasBadgeProperty, e.NewValue is string { Length: > 0 })));

    public static void SetBadge(DependencyObject d, string? value) => d.SetValue(BadgeProperty, string.IsNullOrEmpty(value) ? null : value);
    public static string? GetBadge(DependencyObject d) => (string?)d.GetValue(BadgeProperty);

    /// <summary>True while a badge is set; the collapsed sidebar shows a dot instead of the count.</summary>
    public static readonly DependencyProperty HasBadgeProperty = DependencyProperty.RegisterAttached(
        "HasBadge", typeof(bool), typeof(Shell), new PropertyMetadata(false));

    public static bool GetHasBadge(DependencyObject d) => (bool)d.GetValue(HasBadgeProperty);
}
