using ProofLab.Core.Bench;
using ProofLab.Rendering;

namespace ProofLab.Controls;

// xaml-lint: allow codebehind - positions three text labels from the viewport's lens and scan clock; neither has a XAML surface.
/// <summary>
/// The text that belongs to what the viewport's compose pass draws: the lens label (<c>X-RAY · 96 mm</c>), the scan
/// line's progress and the Wire view's edge count. The shapes are drawn on the GPU; the words are real text, so they
/// use the app's mono face and are read by assistive technology. Never takes input.
/// </summary>
public sealed partial class ScopeLayer : Canvas
{
    private readonly TextBlock _lens = Label(), _scan = Label(), _view = Label(Proof.Domain.Tone.Muted);
    private BenchViewport? _attached;

    public ScopeLayer()
    {
        IsHitTestVisible = false;
        Children.Add(_view);
        Children.Add(_scan);
        Children.Add(_lens);
        SizeChanged += (_, _) => Place();
        Unloaded += (_, _) => Attach(null);
    }

    public BenchViewport? Viewport { get => (BenchViewport?)GetValue(ViewportProperty); set => SetValue(ViewportProperty, value); }
    public static DependencyProperty ViewportProperty { get; } = DependencyProperty.Register(nameof(Viewport), typeof(BenchViewport), typeof(ScopeLayer),
        new PropertyMetadata(null, (d, e) => ((ScopeLayer)d).Attach(e.NewValue as BenchViewport)));

    public Style? LabelStyle { get => (Style?)GetValue(LabelStyleProperty); set => SetValue(LabelStyleProperty, value); }
    public static DependencyProperty LabelStyleProperty { get; } = DependencyProperty.Register(nameof(LabelStyle), typeof(Style), typeof(ScopeLayer),
        new PropertyMetadata(null, (d, e) => { foreach (var child in ((ScopeLayer)d).Children) ((TextBlock)child).Style = e.NewValue as Style; }));

    private static TextBlock Label(Proof.Domain.Tone tone = Proof.Domain.Tone.Accent)
    {
        var text = new TextBlock { Visibility = Visibility.Collapsed };
        Proof.Controls.Ink.SetForeground(text, tone);
        return text;
    }

    private void Attach(BenchViewport? viewport)
    {
        if (_attached is not null) _attached.ScopeChanged -= OnScope;
        _attached = viewport;
        if (viewport is not null) viewport.ScopeChanged += OnScope;
        Place();
    }

    private void OnScope(object? sender, EventArgs e) => Place();

    private void Place()
    {
        if (_attached is null) return;
        var scope = _attached.Scope;

        Show(_view, scope.ViewLabel, 20, ActualHeight - 34);

        if (scope.Lens is { } at)
        {
            // Lower right of the ring, where the prototype's loupe puts it; kept inside the pane.
            var r = scope.LensRadius;
            Show(_lens, scope.LensLabel, Math.Clamp(at.X + r * 0.72, 8, Math.Max(8, ActualWidth - 130)), Math.Clamp(at.Y + r * 0.92, 8, Math.Max(8, ActualHeight - 24)));
        }
        else
        {
            _lens.Visibility = Visibility.Collapsed;
        }

        if (scope.ScanY is { } y)
        {
            // Right-aligned on the side the scan has already covered.
            var above = scope.ScanDown ? y > 28 : y > ActualHeight - 28;
            Show(_scan, scope.ScanLabel, Math.Max(8, ActualWidth - 214), above ? y - 22 : y + 8);
        }
        else
        {
            _scan.Visibility = Visibility.Collapsed;
        }
    }

    private static void Show(TextBlock text, string value, double x, double y)
    {
        if (value.Length == 0) { text.Visibility = Visibility.Collapsed; return; }
        text.Text = value;
        text.Visibility = Visibility.Visible;
        SetLeft(text, Math.Round(x));
        SetTop(text, Math.Round(y));
    }
}
