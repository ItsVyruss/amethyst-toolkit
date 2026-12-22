using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace Amethyst.App;

/// <summary>
/// Short, subtle animations without an animation framework. Each one is a single WPF animation that runs only
/// while something changes (nothing loops or ticks at rest), animates opacity or a transform (no layout work), and
/// is skipped when Windows' "Animation effects" setting is off.
/// </summary>
public static class Motion
{
    /// <summary>Windows' Settings → Accessibility → Visual effects → Animation effects.</summary>
    public static bool Enabled => SystemParameters.ClientAreaAnimation && Core.AppSettings.Current is { Animations: true, GamingMode: not "on" };

    private static readonly IEasingFunction Out = new CubicEase { EasingMode = EasingMode.EaseOut };

    static Motion()
    {
        ((Freezable)Out).Freeze();
    }

    // ---- Page entrance ----

    /// <summary>Fades a new page in while it rises 6 px. Leaves no transform or animation behind afterwards.</summary>
    public static void Enter(FrameworkElement page)
    {
        if (!Enabled) return;
        var shift = new TranslateTransform(0, 6);
        page.RenderTransform = shift;
        page.Opacity = 0;
        var fade = new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(170)) { EasingFunction = Out };
        fade.Completed += (_, _) =>
        {
            page.BeginAnimation(UIElement.OpacityProperty, null);
            page.Opacity = 1;
            page.RenderTransform = Transform.Identity;
        };
        shift.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(6, 0, TimeSpan.FromMilliseconds(200)) { EasingFunction = Out });
        page.BeginAnimation(UIElement.OpacityProperty, fade);
    }

    /// <summary>Fades an element in, e.g. a section that was just expanded or a card that just appeared.</summary>
    public static void Reveal(UIElement element, int ms = 140)
    {
        if (!Enabled) return;
        var fade = new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(ms)) { EasingFunction = Out };
        fade.Completed += (_, _) => { element.BeginAnimation(UIElement.OpacityProperty, null); element.Opacity = 1; };
        element.BeginAnimation(UIElement.OpacityProperty, fade);
    }

    /// <summary>Moves a progress bar to a new value smoothly instead of in jumps.</summary>
    public static void SetProgress(RangeBase bar, double value)
    {
        if (!Enabled || bar.Visibility != Visibility.Visible)
        {
            bar.BeginAnimation(RangeBase.ValueProperty, null);
            bar.Value = value;
            return;
        }
        bar.BeginAnimation(RangeBase.ValueProperty, new DoubleAnimation(value, TimeSpan.FromMilliseconds(220)) { EasingFunction = Out }, HandoffBehavior.SnapshotAndReplace);
    }

    /// <summary>Set on an element that is shown and hidden (e.g. expandable details): it fades in each time it appears.</summary>
    public static readonly DependencyProperty RevealOnShowProperty = DependencyProperty.RegisterAttached(
        "RevealOnShow", typeof(bool), typeof(Motion), new PropertyMetadata(false, (d, e) =>
        {
            if (d is UIElement el && e.NewValue is true)
                el.IsVisibleChanged += (_, v) => { if (v.NewValue is true) Reveal(el); };
        }));

    public static void SetRevealOnShow(DependencyObject d, bool value) => d.SetValue(RevealOnShowProperty, value);
    public static bool GetRevealOnShow(DependencyObject d) => (bool)d.GetValue(RevealOnShowProperty);

    // ---- Busy bars ----

    /// <summary>
    /// Use instead of ProgressBar.IsIndeterminate. WPF keeps an indeterminate bar's animation running even while
    /// the bar is collapsed, waking the CPU every frame for something nobody sees. With Spin, the bar is only
    /// indeterminate while it's actually visible.
    /// </summary>
    public static readonly DependencyProperty SpinProperty = DependencyProperty.RegisterAttached(
        "Spin", typeof(bool), typeof(Motion), new PropertyMetadata(false, OnSpin));

    public static void SetSpin(DependencyObject d, bool value) => d.SetValue(SpinProperty, value);
    public static bool GetSpin(DependencyObject d) => (bool)d.GetValue(SpinProperty);

    private static readonly DependencyProperty SpinHookedProperty = DependencyProperty.RegisterAttached(
        "SpinHooked", typeof(bool), typeof(Motion), new PropertyMetadata(false));

    private static void OnSpin(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not System.Windows.Controls.ProgressBar bar) return;
        if (!(bool)bar.GetValue(SpinHookedProperty))
        {
            bar.SetValue(SpinHookedProperty, true);
            bar.IsVisibleChanged += (_, _) => ApplySpin(bar);
        }
        ApplySpin(bar);
    }

    private static void ApplySpin(System.Windows.Controls.ProgressBar bar) => bar.IsIndeterminate = GetSpin(bar) && bar.IsVisible;

    // ---- Hover and press, for control templates ----

    /// <summary>
    /// Set on an element inside a control template: its opacity follows the control's hover state, fading in to this
    /// value on mouse-over and out again on leave. Used for hover backgrounds so they ease instead of snapping.
    /// </summary>
    public static readonly DependencyProperty HoverOpacityProperty = DependencyProperty.RegisterAttached(
        "HoverOpacity", typeof(double), typeof(Motion), new PropertyMetadata(double.NaN, OnHoverOpacity));

    public static void SetHoverOpacity(DependencyObject d, double value) => d.SetValue(HoverOpacityProperty, value);
    public static double GetHoverOpacity(DependencyObject d) => (double)d.GetValue(HoverOpacityProperty);

    /// <summary>Set on the root of a button template: it scales down slightly while pressed.</summary>
    public static readonly DependencyProperty PressScaleProperty = DependencyProperty.RegisterAttached(
        "PressScale", typeof(bool), typeof(Motion), new PropertyMetadata(false, OnPressScale));

    public static void SetPressScale(DependencyObject d, bool value) => d.SetValue(PressScaleProperty, value);
    public static bool GetPressScale(DependencyObject d) => (bool)d.GetValue(PressScaleProperty);

    private static void OnHoverOpacity(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not FrameworkElement fe || double.IsNaN((double)e.NewValue)) return;
        fe.Opacity = 0;
        fe.IsHitTestVisible = false;
        Attach(fe, owner =>
        {
            void Update()
            {
                var to = owner.IsMouseOver && owner.IsEnabled ? GetHoverOpacity(fe) : 0;
                Animate(fe, UIElement.OpacityProperty, to, to > 0 ? 110 : 160);
            }
            owner.MouseEnter += (_, _) => Update();
            owner.MouseLeave += (_, _) => Update();
            owner.IsEnabledChanged += (_, _) => Update();
            if (owner.IsMouseOver) Update();
        });
    }

    private static void OnPressScale(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not FrameworkElement fe || e.NewValue is not true) return;
        var scale = new ScaleTransform(1, 1);
        fe.RenderTransformOrigin = new Point(0.5, 0.5);
        fe.RenderTransform = scale;
        Attach(fe, owner =>
        {
            void Set(double to)
            {
                if (!Enabled) { scale.BeginAnimation(ScaleTransform.ScaleXProperty, null); scale.BeginAnimation(ScaleTransform.ScaleYProperty, null); return; }
                var a = new DoubleAnimation(to, TimeSpan.FromMilliseconds(to < 1 ? 70 : 120)) { EasingFunction = Out };
                scale.BeginAnimation(ScaleTransform.ScaleXProperty, a);
                scale.BeginAnimation(ScaleTransform.ScaleYProperty, a);
            }
            owner.PreviewMouseLeftButtonDown += (_, _) => Set(0.97);
            owner.PreviewMouseLeftButtonUp += (_, _) => Set(1);
            owner.MouseLeave += (_, _) => Set(1);
            owner.LostMouseCapture += (_, _) => Set(1);
        });
    }

    /// <summary>Runs <paramref name="hook"/> once, with the control that owns this template part.</summary>
    /// <summary>
    /// For a switch template's knob: slides it this many px to the right while the owning toggle is checked.
    /// Only a flip by the user animates, so pages don't open with every switch sliding into place.
    /// </summary>
    public static readonly DependencyProperty SlideOnCheckProperty = DependencyProperty.RegisterAttached(
        "SlideOnCheck", typeof(double), typeof(Motion), new PropertyMetadata(double.NaN, OnSlideOnCheck));

    public static void SetSlideOnCheck(DependencyObject d, double value) => d.SetValue(SlideOnCheckProperty, value);
    public static double GetSlideOnCheck(DependencyObject d) => (double)d.GetValue(SlideOnCheckProperty);

    private static void OnSlideOnCheck(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not FrameworkElement knob || e.NewValue is not double distance || double.IsNaN(distance)) return;
        var shift = new TranslateTransform();
        knob.RenderTransform = shift;
        Attach(knob, owner =>
        {
            if (owner is not System.Windows.Controls.Primitives.ToggleButton toggle) return;
            shift.X = toggle.IsChecked == true ? distance : 0;
            // Slide only when the user flips it; state loaded or set in code (a refresh, a preset) just snaps.
            toggle.Checked += (_, _) => Slide(shift, distance, toggle.IsMouseOver || toggle.IsKeyboardFocused);
            toggle.Unchecked += (_, _) => Slide(shift, 0, toggle.IsMouseOver || toggle.IsKeyboardFocused);
            toggle.Indeterminate += (_, _) => Slide(shift, 0, false);
        });
    }

    private static void Slide(TranslateTransform shift, double to, bool animate)
    {
        if (!Enabled || !animate) { shift.BeginAnimation(TranslateTransform.XProperty, null); shift.X = to; return; }
        shift.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(to, TimeSpan.FromMilliseconds(140)) { EasingFunction = Out }, HandoffBehavior.SnapshotAndReplace);
    }

    private static void Attach(FrameworkElement part, Action<FrameworkElement> hook)
    {
        if (part.TemplatedParent is FrameworkElement owner) { hook(owner); return; }
        RoutedEventHandler? loaded = null;
        loaded = (_, _) =>
        {
            part.Loaded -= loaded;
            if ((part.TemplatedParent ?? VisualTreeHelper.GetParent(part)) is FrameworkElement o) hook(o);
        };
        part.Loaded += loaded;
    }

    private static void Animate(UIElement target, DependencyProperty property, double to, int ms)
    {
        if (!Enabled)
        {
            target.BeginAnimation(property, null);
            target.SetValue(property, to);
            return;
        }
        target.BeginAnimation(property, new DoubleAnimation(to, TimeSpan.FromMilliseconds(ms)) { EasingFunction = Out }, HandoffBehavior.SnapshotAndReplace);
    }
}
