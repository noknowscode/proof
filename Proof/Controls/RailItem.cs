using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Data;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Shapes;
using Uno.Toolkit.UI;

namespace Proof.Controls;

/// <summary>Extra mark a rail cell draws on hover/focus, taken from the destination's own concept (SPEC Design Brief).</summary>
public enum RailVariant { None, Guide, Ring, Dimension, Scale, Quadrants, TextOnly }

/// <summary>
/// A navigation-rail cell drawn as a fixed 64×64 inspection frame (SPEC Design Brief, "Navigation rail").
/// It derives from <see cref="TabBarItem"/>, so the rail stays a Toolkit TabBar that drives the Visibility region.
/// The template owns every visual; this class only maps pointer, focus, selection and toggle input to its
/// visual states, and builds the per-item anchor squares, whose staggered reveal has no XAML surface.
/// </summary>
public partial class RailItem : TabBarItem
{
    private const double AnchorSize = 2.4;
    private const int AnchorDelayMs = 80, AnchorStaggerMs = 35;

    private readonly List<Rectangle> _anchors = [];
    private Canvas? _anchorHost;
    private Storyboard? _anchorReveal;
    private bool _pointerOver, _pressed;

    public RailItem()
    {
        DefaultStyleKey = typeof(RailItem);
        RegisterPropertyChangedCallback(IsSelectedProperty, (_, _) => UpdateStates(true));
    }

    public static DependencyProperty IconDataProperty { get; } =
        DependencyProperty.Register(nameof(IconData), typeof(Geometry), typeof(RailItem), new PropertyMetadata(null));

    /// <summary>Stroke path from Themes/Icons.xaml, in the 24-unit icon space.</summary>
    public Geometry? IconData { get => (Geometry?)GetValue(IconDataProperty); set => SetValue(IconDataProperty, value); }

    public static DependencyProperty AnchorsProperty { get; } =
        DependencyProperty.Register(nameof(Anchors), typeof(string), typeof(RailItem), new PropertyMetadata(null, (d, _) => ((RailItem)d).BuildAnchors()));

    /// <summary>Space-separated "x,y" pairs: the icon's vertices, revealed as hollow anchor squares on engage.</summary>
    public string? Anchors { get => (string?)GetValue(AnchorsProperty); set => SetValue(AnchorsProperty, value); }

    public static DependencyProperty VariantProperty { get; } =
        DependencyProperty.Register(nameof(Variant), typeof(RailVariant), typeof(RailItem), new PropertyMetadata(RailVariant.None, (d, _) => ((RailItem)d).UpdateStates(false)));

    public RailVariant Variant { get => (RailVariant)GetValue(VariantProperty); set => SetValue(VariantProperty, value); }

    public static DependencyProperty IsToggleOnProperty { get; } =
        DependencyProperty.Register(nameof(IsToggleOn), typeof(bool), typeof(RailItem), new PropertyMetadata(false, (d, _) => ((RailItem)d).UpdateStates(true)));

    /// <summary>For panel toggles (not destinations): on draws dashed brackets, so a toggle reads differently from a destination.</summary>
    public bool IsToggleOn { get => (bool)GetValue(IsToggleOnProperty); set => SetValue(IsToggleOnProperty, value); }

    public static DependencyProperty ShowBadgeProperty { get; } =
        DependencyProperty.Register(nameof(ShowBadge), typeof(bool), typeof(RailItem), new PropertyMetadata(false, (d, _) => ((RailItem)d).UpdateStates(false)));

    /// <summary>Caution dot (for example a tool due for calibration).</summary>
    public bool ShowBadge { get => (bool)GetValue(ShowBadgeProperty); set => SetValue(ShowBadgeProperty, value); }

    public static DependencyProperty ShortcutProperty { get; } =
        DependencyProperty.Register(nameof(Shortcut), typeof(string), typeof(RailItem), new PropertyMetadata(null, (d, _) => ((RailItem)d).BuildToolTip()));

    /// <summary>Keycap shown in the tooltip.</summary>
    public string? Shortcut { get => (string?)GetValue(ShortcutProperty); set => SetValue(ShortcutProperty, value); }

    public static DependencyProperty TipProperty { get; } =
        DependencyProperty.Register(nameof(Tip), typeof(string), typeof(RailItem), new PropertyMetadata(null, (d, _) => ((RailItem)d).BuildToolTip()));

    /// <summary>Tooltip text: the name plus status, for example "Tools · MC-25 due in 10 days".</summary>
    public string? Tip { get => (string?)GetValue(TipProperty); set => SetValue(TipProperty, value); }

    protected override void OnApplyTemplate()
    {
        base.OnApplyTemplate();
        _anchorHost = GetTemplateChild("AnchorHost") as Canvas;
        BuildAnchors();
        BuildToolTip();
        UpdateStates(false);
    }

    // The tooltip lives in a popup, outside the template, so TemplatedParent bindings cannot reach it.
    private void BuildToolTip()
    {
        if (string.IsNullOrEmpty(Tip)) return;
        var content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = (double)Application.Current.Resources["Space100"] };
        content.Children.Add(new TextBlock { Text = Tip, VerticalAlignment = VerticalAlignment.Center });
        if (!string.IsNullOrEmpty(Shortcut))
        {
            content.Children.Add(new ContentControl { Content = Shortcut, Style = (Style)Application.Current.Resources["KeycapStyle"] });
        }
        ToolTipService.SetToolTip(this, new ToolTip { Content = content, Placement = PlacementMode.Right });
    }

    protected override void OnPointerEntered(PointerRoutedEventArgs e) { base.OnPointerEntered(e); _pointerOver = true; UpdateStates(true); }
    protected override void OnPointerExited(PointerRoutedEventArgs e) { base.OnPointerExited(e); _pointerOver = _pressed = false; UpdateStates(true); }
    protected override void OnPointerCanceled(PointerRoutedEventArgs e) { base.OnPointerCanceled(e); _pointerOver = _pressed = false; UpdateStates(true); }
    protected override void OnPointerCaptureLost(PointerRoutedEventArgs e) { base.OnPointerCaptureLost(e); _pressed = false; UpdateStates(true); }
    protected override void OnPointerPressed(PointerRoutedEventArgs e) { base.OnPointerPressed(e); _pressed = true; UpdateStates(true); }
    protected override void OnPointerReleased(PointerRoutedEventArgs e) { base.OnPointerReleased(e); _pressed = false; UpdateStates(true); }
    protected override void OnGotFocus(RoutedEventArgs e) { base.OnGotFocus(e); UpdateStates(true); }
    protected override void OnLostFocus(RoutedEventArgs e) { base.OnLostFocus(e); UpdateStates(true); }

    public static DependencyProperty ReducedMotionProperty { get; } =
        DependencyProperty.Register(nameof(ReducedMotion), typeof(bool), typeof(RailItem), new PropertyMetadata(false));

    /// <summary>Reduced motion (SPEC Design Brief → Motion): states and anchors change without animating.</summary>
    public bool ReducedMotion { get => (bool)GetValue(ReducedMotionProperty); set => SetValue(ReducedMotionProperty, value); }

    private void UpdateStates(bool useTransitions)
    {
        useTransitions &= !ReducedMotion;
        var keyboardFocus = FocusState == FocusState.Keyboard;
        var engaged = _pointerOver || keyboardFocus;

        VisualStateManager.GoToState(this, _pressed ? "Pressed" : engaged ? "Engaged" : "Rest", useTransitions);
        VisualStateManager.GoToState(this, IsToggleOn ? "ToggleOn" : IsSelected ? "Destination" : "Unmarked", useTransitions);
        VisualStateManager.GoToState(this, engaged || _pressed || IsSelected || IsToggleOn ? "Lit" : "Dim", useTransitions);
        VisualStateManager.GoToState(this, keyboardFocus ? "KeyboardFocused" : "Unfocused", useTransitions);
        VisualStateManager.GoToState(this, ShowBadge ? "Badge" : "NoBadge", false);
        VisualStateManager.GoToState(this, Variant.ToString(), false);
        RevealAnchors(engaged || _pressed);
        if (ReducedMotion) SkipStateAnimations();
    }

    // Jumps every running state storyboard to its end value, so a state change under reduced motion is instant.
    private void SkipStateAnimations()
    {
        if (VisualTreeHelper.GetChildrenCount(this) == 0 || VisualTreeHelper.GetChild(this, 0) is not FrameworkElement root) return;
        foreach (var group in VisualStateManager.GetVisualStateGroups(root))
            group.CurrentState?.Storyboard?.SkipToFill();
    }

    private void BuildAnchors()
    {
        if (_anchorHost is null) return;
        _anchorHost.Children.Clear();
        _anchors.Clear();
        _anchorReveal = null;

        foreach (var pair in (Anchors ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            var xy = pair.Split(',');
            if (xy.Length != 2
                || !double.TryParse(xy[0], System.Globalization.CultureInfo.InvariantCulture, out var x)
                || !double.TryParse(xy[1], System.Globalization.CultureInfo.InvariantCulture, out var y)) continue;

            // Hollow square: Background fill, OnSurface stroke (prototype .an), from the template's brushes.
            var square = new Rectangle
            {
                Width = AnchorSize,
                Height = AnchorSize,
                StrokeThickness = 0.7,
                Opacity = 0,
                RenderTransform = new ScaleTransform { CenterX = AnchorSize / 2, CenterY = AnchorSize / 2, ScaleX = 0.2, ScaleY = 0.2 },
            };
            square.SetBinding(Shape.FillProperty, new Binding { Path = new PropertyPath(nameof(Background)), Source = _anchorHost });
            square.SetBinding(Shape.StrokeProperty, new Binding { Path = new PropertyPath(nameof(Tag)), Source = _anchorHost });
            Canvas.SetLeft(square, x);
            Canvas.SetTop(square, y);
            _anchorHost.Children.Add(square);
            _anchors.Add(square);
        }
    }

    // Each anchor appears 80 ms after the brackets start, 35 ms after the previous one, and all leave at once
    // (prototype: transition-delay calc(80ms + var(--d))). A VisualState cannot hold per-instance delays.
    private void RevealAnchors(bool show)
    {
        if (_anchors.Count == 0) return;
        _anchorReveal?.Stop();
        var sb = new Storyboard();
        var fast = (Duration)Application.Current.Resources["MotionFast"];
        var ease = (EasingFunctionBase)Application.Current.Resources["MotionEase"];

        for (var i = 0; i < _anchors.Count; i++)
        {
            var begin = show && !ReducedMotion ? TimeSpan.FromMilliseconds(AnchorDelayMs + AnchorStaggerMs * i) : TimeSpan.Zero;
            var target = show ? 1.0 : 0.0;
            var scale = show ? 1.0 : 0.2;
            Add(sb, _anchors[i], "Opacity", target, begin, fast, ease);
            Add(sb, _anchors[i], "(UIElement.RenderTransform).(ScaleTransform.ScaleX)", scale, begin, fast, ease);
            Add(sb, _anchors[i], "(UIElement.RenderTransform).(ScaleTransform.ScaleY)", scale, begin, fast, ease);
        }

        _anchorReveal = sb;
        sb.Begin();
        if (ReducedMotion) sb.SkipToFill();

        static void Add(Storyboard sb, DependencyObject target, string path, double to, TimeSpan begin, Duration duration, EasingFunctionBase ease)
        {
            var a = new DoubleAnimation { To = to, BeginTime = begin, Duration = duration, EasingFunction = ease };
            Storyboard.SetTarget(a, target);
            Storyboard.SetTargetProperty(a, path);
            sb.Children.Add(a);
        }
    }
}
