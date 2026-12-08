using Proof.Domain;

namespace Proof.Controls;

/// <summary>
/// The inspector's macro view: the part photo at <see cref="Zoom"/> × the lens width, translated so the point at
/// (<see cref="X"/>, <see cref="Y"/>) percent sits at the centre. Offsets depend on the lens's own size, which has no
/// XAML surface, so the arrangement lives here. Clipped to its bounds.
/// </summary>
public partial class MacroLens : Grid
{
    private readonly Image _image = new() { Stretch = Stretch.Fill, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top };
    private readonly TranslateTransform _shift = new();

    public MacroLens()
    {
        _image.RenderTransform = _shift;
        // A Canvas host: a Grid would clip the oversized image to its layout slot before the shift moves it.
        var host = new Canvas();
        host.Children.Add(_image);
        Children.Insert(0, host);
        SizeChanged += (_, _) => Place();
    }

    public ImageSource? Source { get => (ImageSource?)GetValue(SourceProperty); set => SetValue(SourceProperty, value); }
    public static DependencyProperty SourceProperty { get; } = DependencyProperty.Register(nameof(Source), typeof(ImageSource), typeof(MacroLens),
        new PropertyMetadata(null, (d, e) => ((MacroLens)d)._image.Source = (ImageSource?)e.NewValue));

    public double Zoom { get => (double)GetValue(ZoomProperty); set => SetValue(ZoomProperty, value); }
    public static DependencyProperty ZoomProperty { get; } = Reg(nameof(Zoom), 3.0);

    public double X { get => (double)GetValue(XProperty); set => SetValue(XProperty, value); }
    public static DependencyProperty XProperty { get; } = Reg(nameof(X), 50.0);

    public double Y { get => (double)GetValue(YProperty); set => SetValue(YProperty, value); }
    public static DependencyProperty YProperty { get; } = Reg(nameof(Y), 50.0);

    private static DependencyProperty Reg(string name, double value) =>
        DependencyProperty.Register(name, typeof(double), typeof(MacroLens), new PropertyMetadata(value, (d, _) => ((MacroLens)d).Place()));

    private void Place()
    {
        var w = ActualWidth; var h = ActualHeight;
        if (w <= 0 || h <= 0) return;
        Clip = new RectangleGeometry { Rect = new(0, 0, w, h) };
        var imgW = Zoom * w;
        var imgH = imgW * PhotoFrame.Height / PhotoFrame.Width;
        _image.Width = imgW;
        _image.Height = imgH;
        _shift.X = w / 2 - imgW * X / 100;
        _shift.Y = h / 2 - imgH * Y / 100;
    }
}
