using Microsoft.UI.Xaml.Data;
using Microsoft.UI.Xaml.Shapes;
using Proof.Domain;

namespace Proof.Controls;

/// <summary>
/// Maps the domain's semantic <see cref="Tone"/> onto theme role brushes. One palette sits in the shell; its brushes
/// are set with {ThemeResource} in XAML, so they resolve against the window's theme (IThemeService scopes the window
/// content, while code lookups resolve at app scope). Elements bind to the palette, so a theme switch repaints them.
/// </summary>
public sealed partial class InkPalette : FrameworkElement
{
    internal static InkPalette? Current { get; private set; }
    private static readonly List<WeakReference<FrameworkElement>> Pending = [];

    public InkPalette()
    {
        Visibility = Visibility.Collapsed;
        Current = this;
        foreach (var w in Pending.ToArray())
            if (w.TryGetTarget(out var e)) Ink.Apply(e);
        Pending.Clear();
    }

    internal static void Defer(FrameworkElement e) => Pending.Add(new(e));

    public Brush? Text { get => (Brush?)GetValue(TextProperty); set => SetValue(TextProperty, value); }
    public static DependencyProperty TextProperty { get; } = Reg(nameof(Text));
    public Brush? Muted { get => (Brush?)GetValue(MutedProperty); set => SetValue(MutedProperty, value); }
    public static DependencyProperty MutedProperty { get; } = Reg(nameof(Muted));
    public Brush? Dim { get => (Brush?)GetValue(DimProperty); set => SetValue(DimProperty, value); }
    public static DependencyProperty DimProperty { get; } = Reg(nameof(Dim));
    public Brush? Bad { get => (Brush?)GetValue(BadProperty); set => SetValue(BadProperty, value); }
    public static DependencyProperty BadProperty { get; } = Reg(nameof(Bad));
    public Brush? Accent { get => (Brush?)GetValue(AccentProperty); set => SetValue(AccentProperty, value); }
    public static DependencyProperty AccentProperty { get; } = Reg(nameof(Accent));
    public Brush? AccentText { get => (Brush?)GetValue(AccentTextProperty); set => SetValue(AccentTextProperty, value); }
    public static DependencyProperty AccentTextProperty { get; } = Reg(nameof(AccentText));
    public Brush? Caution { get => (Brush?)GetValue(CautionProperty); set => SetValue(CautionProperty, value); }
    public static DependencyProperty CautionProperty { get; } = Reg(nameof(Caution));
    public Brush? Pass { get => (Brush?)GetValue(PassProperty); set => SetValue(PassProperty, value); }
    public static DependencyProperty PassProperty { get; } = Reg(nameof(Pass));

    private static DependencyProperty Reg(string name) =>
        DependencyProperty.Register(name, typeof(Brush), typeof(InkPalette), new PropertyMetadata(null));
}

/// <summary>Attached tone properties: <c>ctl:Ink.Foreground="{Binding StateTone}"</c> paints the element with that tone's brush.</summary>
public static class Ink
{
    public static readonly DependencyProperty ForegroundProperty = Attached("Foreground");
    public static Tone GetForeground(DependencyObject d) => (Tone)d.GetValue(ForegroundProperty);
    public static void SetForeground(DependencyObject d, Tone v) => d.SetValue(ForegroundProperty, v);

    public static readonly DependencyProperty FillProperty = Attached("Fill");
    public static Tone GetFill(DependencyObject d) => (Tone)d.GetValue(FillProperty);
    public static void SetFill(DependencyObject d, Tone v) => d.SetValue(FillProperty, v);

    public static readonly DependencyProperty StrokeProperty = Attached("Stroke");
    public static Tone GetStroke(DependencyObject d) => (Tone)d.GetValue(StrokeProperty);
    public static void SetStroke(DependencyObject d, Tone v) => d.SetValue(StrokeProperty, v);

    public static readonly DependencyProperty BackgroundProperty = Attached("Background");
    public static Tone GetBackground(DependencyObject d) => (Tone)d.GetValue(BackgroundProperty);
    public static void SetBackground(DependencyObject d, Tone v) => d.SetValue(BackgroundProperty, v);

    public static readonly DependencyProperty BorderProperty = Attached("Border");
    public static Tone GetBorder(DependencyObject d) => (Tone)d.GetValue(BorderProperty);
    public static void SetBorder(DependencyObject d, Tone v) => d.SetValue(BorderProperty, v);

    // Which attached properties an element uses; set on first assignment so Apply only rebinds those.
    private static readonly DependencyProperty UsedProperty =
        DependencyProperty.RegisterAttached("InkUsed", typeof(int), typeof(Ink), new PropertyMetadata(0));

    private static DependencyProperty Attached(string name) =>
        DependencyProperty.RegisterAttached(name, typeof(Tone), typeof(Ink), new PropertyMetadata((Tone)(-1), OnChanged));

    private static readonly (DependencyProperty Ink, Func<FrameworkElement, DependencyProperty?> Target)[] Map =
    [
        (ForegroundProperty, e => e switch { TextBlock => TextBlock.ForegroundProperty, Control => Control.ForegroundProperty, _ => null }),
        (FillProperty, e => e is Shape ? Shape.FillProperty : null),
        (StrokeProperty, e => e is Shape ? Shape.StrokeProperty : null),
        (BackgroundProperty, e => e switch { Border => Border.BackgroundProperty, Panel => Panel.BackgroundProperty, Control => Control.BackgroundProperty, _ => null }),
        (BorderProperty, e => e switch { Border => Border.BorderBrushProperty, Control => Control.BorderBrushProperty, _ => null }),
    ];

    private static void OnChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not FrameworkElement fe) return;
        var bit = 1 << Array.FindIndex(Map, m => m.Ink == e.Property);
        fe.SetValue(UsedProperty, (int)fe.GetValue(UsedProperty) | bit);
        if (InkPalette.Current is null) InkPalette.Defer(fe);
        else Apply(fe);
    }

    internal static void Apply(FrameworkElement fe)
    {
        var used = (int)fe.GetValue(UsedProperty);
        for (var i = 0; i < Map.Length; i++)
        {
            if ((used & (1 << i)) == 0 || Map[i].Target(fe) is not { } target) continue;
            var tone = (Tone)fe.GetValue(Map[i].Ink);
            if (!Enum.IsDefined(tone)) continue;
            fe.SetBinding(target, new Binding { Source = InkPalette.Current, Path = new PropertyPath(tone.ToString()) });
        }
    }
}
