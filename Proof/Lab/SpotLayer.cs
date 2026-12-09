using Microsoft.UI.Xaml.Controls;
using Proof.Domain;
using ProofLab.Rendering;

namespace Proof.Controls;

/// <summary>
/// The inspection points over the GPU stage: one templated mark per point, kept on its place on the part by projecting
/// the point's position on the model through the viewport's camera. Points that turn away off-screen are hidden.
/// </summary>
public sealed partial class SpotLayer : Canvas
{
    private const double Half = 24;
    private BenchViewport? _attached;

    public SpotLayer()
    {
        SizeChanged += (_, _) => Place();
        Unloaded += (_, _) => Attach(null);
    }

    public BenchViewport? Viewport { get => (BenchViewport?)GetValue(ViewportProperty); set => SetValue(ViewportProperty, value); }
    public static DependencyProperty ViewportProperty { get; } = DependencyProperty.Register(nameof(Viewport), typeof(BenchViewport), typeof(SpotLayer),
        new PropertyMetadata(null, (d, e) => ((SpotLayer)d).Attach(e.NewValue as BenchViewport)));

    /// <summary>The stage's <see cref="Spot"/> list.</summary>
    public object? Spots { get => GetValue(SpotsProperty); set => SetValue(SpotsProperty, value); }
    public static DependencyProperty SpotsProperty { get; } = DependencyProperty.Register(nameof(Spots), typeof(object), typeof(SpotLayer),
        new PropertyMetadata(null, (d, _) => ((SpotLayer)d).Rebuild()));

    public DataTemplate? SpotTemplate { get => (DataTemplate?)GetValue(SpotTemplateProperty); set => SetValue(SpotTemplateProperty, value); }
    public static DependencyProperty SpotTemplateProperty { get; } = DependencyProperty.Register(nameof(SpotTemplate), typeof(DataTemplate), typeof(SpotLayer),
        new PropertyMetadata(null, (d, _) => { var layer = (SpotLayer)d; layer.Children.Clear(); layer.Rebuild(); }));

    private void Attach(BenchViewport? viewport)
    {
        if (_attached is not null) _attached.CameraChanged -= OnCamera;
        _attached = viewport;
        if (viewport is not null) viewport.CameraChanged += OnCamera;
        Place();
    }

    private void OnCamera(object? sender, EventArgs e) => Place();

    private void Rebuild()
    {
        var spots = Spots as IEnumerable<Spot> is { } list && Spots is not ImmutableArray<Spot> { IsDefault: true } ? list.ToArray() : [];
        while (Children.Count > spots.Length) Children.RemoveAt(Children.Count - 1);
        while (Children.Count < spots.Length) Children.Add(new ContentControl { ContentTemplate = SpotTemplate, IsTabStop = false });
        for (var i = 0; i < spots.Length; i++) ((ContentControl)Children[i]).Content = spots[i];
        Place();
    }

    private void Place()
    {
        if (_attached is null) return;
        for (var i = 0; i < Children.Count && i < Camera.Anchors.Length; i++)
        {
            var mark = (FrameworkElement)Children[i];
            var (x, y, z) = Camera.Anchors[i];
            if (_attached.Project(new System.Numerics.Vector3(x, y, z)) is { } at && at.X > Half && at.Y > Half && at.X < ActualWidth - Half && at.Y < ActualHeight - Half)
            {
                mark.Visibility = Visibility.Visible;
                SetLeft(mark, Math.Round(at.X - Half));
                SetTop(mark, Math.Round(at.Y - Half));
            }
            else
            {
                mark.Visibility = Visibility.Collapsed;
            }
        }
    }
}
