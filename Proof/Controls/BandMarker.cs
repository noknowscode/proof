using Windows.Foundation;

namespace Proof.Controls;

/// <summary>Places its child centred at <see cref="Percent"/> of its own width: the reading marker on a tolerance band.</summary>
public partial class BandMarker : Panel
{
    public double Percent { get => (double)GetValue(PercentProperty); set => SetValue(PercentProperty, value); }
    public static DependencyProperty PercentProperty { get; } = DependencyProperty.Register(nameof(Percent), typeof(double), typeof(BandMarker),
        new PropertyMetadata(50.0, (d, _) => ((BandMarker)d).InvalidateArrange()));

    protected override Size MeasureOverride(Size available)
    {
        foreach (var c in Children) c.Measure(available);
        return new Size(double.IsInfinity(available.Width) ? 0 : available.Width, Children.Count > 0 ? Children[0].DesiredSize.Height : 0);
    }

    protected override Size ArrangeOverride(Size final)
    {
        foreach (var c in Children)
        {
            var w = c.DesiredSize.Width;
            c.Arrange(new Rect(final.Width * Percent / 100 - w / 2, 0, w, c.DesiredSize.Height));
        }
        return final;
    }
}
