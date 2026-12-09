using System.Collections.Immutable;
using System.Diagnostics;
using System.Windows.Input;
using Microsoft.UI.Xaml.Input;
using Proof.Domain;
using SkiaSharp;
using Uno.WinUI.Graphics2DSK;
using Windows.Foundation;

namespace Proof.Controls;

/// <summary>
/// The stage's part viewport (SPEC step 6): the wireframe and stress views, the scan transition between them and the
/// photo, drag to turn with inertia, and the X-ray loupe over the photo. Sits in the stage's 779 × 1092 frame on top of
/// the photo. Pointer input is read from the frame (the parent), so the photo hotspots above stay clickable.
/// The store owns mode, load and point status; this control owns only view state (pose, lens, scan clock).
/// Draws nothing where Skia rendering is unavailable; the photo and its hotspots still work there.
/// </summary>
public partial class PartViewport : UserControl
{
    private readonly Grid _host = new();
    private readonly ViewportCanvas? _canvas;
    private readonly StageCanvas _gpu = new();
    private readonly PartRenderer _renderer = new();
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(16) };
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private UIElement? _input;

    private Pose _pose = Pose.Home;
    private double _vYaw, _vPitch, _liveLoad;
    private ViewMode _drawMode = ViewMode.Wire;
    private int _scanDir; private double _scanStart, _scanDur = 950;
    private (float X, float Y)? _lens, _lensTarget;
    private bool _lensPinned;
    private float _lensR = 120;
    private (double X, double Y, bool Moved)? _drag;
    private int _hover = -1;
    private bool _wasLive;
    private StressField _field = StressModel.Evaluate([.. Enumerable.Repeat(PointStatus.Open, 8)]);
    private PartInk _ink = new(SKColors.Empty, SKColors.Empty, SKColors.Empty, SKColors.Empty, SKColors.Empty, SKColors.Empty, SKColors.Empty, SKColors.Empty, SKColors.Empty);

    public PartViewport()
    {
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(this, "Part model. Drag or use the arrow keys to turn it");
        // The GPU layer goes under the SkiaSharp overlay. It draws only with the WebGPU backend; otherwise it stays empty.
        // PROOF_NO_GPU=1 leaves it out: the SkiaSharp drawing on its own, for comparison captures and as a switch if a driver misbehaves.
        if (Environment.GetEnvironmentVariable("PROOF_NO_GPU") != "1") _host.Children.Add(_gpu);
        if (SKCanvasElement.IsSupportedOnCurrentPlatform())
        {
            _canvas = new ViewportCanvas(_renderer);
            _host.Children.Add(_canvas);
        }
        Content = _host;
        UseSystemFocusVisuals = true;
        _timer.Tick += (_, _) => Tick();
        Loaded += (_, _) => Attach();
        Unloaded += (_, _) => Detach();
        ActualThemeChanged += (_, _) => ReadInk();
    }

    // ===== properties bound from the stage =====

    public ViewMode Mode { get => (ViewMode)GetValue(ModeProperty); set => SetValue(ModeProperty, value); }
    public static DependencyProperty ModeProperty { get; } = DependencyProperty.Register(nameof(Mode), typeof(ViewMode), typeof(PartViewport),
        new PropertyMetadata(ViewMode.Photo, (d, e) => ((PartViewport)d).OnModeChanged((ViewMode)e.OldValue, (ViewMode)e.NewValue)));

    /// <summary>The proof load on screen, kN. The drawing eases toward it. (Named LoadKn: a property called Load collides with x:Load in the XAML generator.)</summary>
    public double LoadKn { get => (double)GetValue(LoadKnProperty); set => SetValue(LoadKnProperty, value); }
    public static DependencyProperty LoadKnProperty { get; } = Reg(nameof(LoadKn), typeof(double), 0d);

    /// <summary>Point status (<see cref="ImmutableArray{PointStatus}"/>); empty when no part is open.</summary>
    public object? Status { get => GetValue(StatusProperty); set => SetValue(StatusProperty, value); }
    public static DependencyProperty StatusProperty { get; } = DependencyProperty.Register(nameof(Status), typeof(object), typeof(PartViewport),
        new PropertyMetadata(null, (d, _) => ((PartViewport)d).OnStatusChanged()));

    public int Selected { get => (int)GetValue(SelectedProperty); set => SetValue(SelectedProperty, value); }
    public static DependencyProperty SelectedProperty { get; } = Reg(nameof(Selected), typeof(int), -1);

    public bool LoupeOn { get => (bool)GetValue(LoupeOnProperty); set => SetValue(LoupeOnProperty, value); }
    public static DependencyProperty LoupeOnProperty { get; } = Reg(nameof(LoupeOn), typeof(bool), false);

    public bool ReducedMotion { get => (bool)GetValue(ReducedMotionProperty); set => SetValue(ReducedMotionProperty, value); }
    public static DependencyProperty ReducedMotionProperty { get; } = Reg(nameof(ReducedMotion), typeof(bool), false);

    /// <summary>Runs with the point index when an anchor is clicked in the wireframe or stress view.</summary>
    public ICommand? PickCommand { get => (ICommand?)GetValue(PickCommandProperty); set => SetValue(PickCommandProperty, value); }
    public static DependencyProperty PickCommandProperty { get; } = DependencyProperty.Register(nameof(PickCommand), typeof(ICommand), typeof(PartViewport), new PropertyMetadata(null));

    // Theme role brushes (bound with {ThemeResource}); the drawing never picks a colour itself.
    public Brush? LineBrush { get => (Brush?)GetValue(LineBrushProperty); set => SetValue(LineBrushProperty, value); }
    public static DependencyProperty LineBrushProperty { get; } = InkReg(nameof(LineBrush));
    public Brush? GroundBrush { get => (Brush?)GetValue(GroundBrushProperty); set => SetValue(GroundBrushProperty, value); }
    public static DependencyProperty GroundBrushProperty { get; } = InkReg(nameof(GroundBrush));
    public Brush? AccentBrush { get => (Brush?)GetValue(AccentBrushProperty); set => SetValue(AccentBrushProperty, value); }
    public static DependencyProperty AccentBrushProperty { get; } = InkReg(nameof(AccentBrush));
    public Brush? OnAccentBrush { get => (Brush?)GetValue(OnAccentBrushProperty); set => SetValue(OnAccentBrushProperty, value); }
    public static DependencyProperty OnAccentBrushProperty { get; } = InkReg(nameof(OnAccentBrush));
    public Brush? BadBrush { get => (Brush?)GetValue(BadBrushProperty); set => SetValue(BadBrushProperty, value); }
    public static DependencyProperty BadBrushProperty { get; } = InkReg(nameof(BadBrush));
    public Brush? MutedBrush { get => (Brush?)GetValue(MutedBrushProperty); set => SetValue(MutedBrushProperty, value); }
    public static DependencyProperty MutedBrushProperty { get; } = InkReg(nameof(MutedBrush));
    public Brush? RampLowBrush { get => (Brush?)GetValue(RampLowBrushProperty); set => SetValue(RampLowBrushProperty, value); }
    public static DependencyProperty RampLowBrushProperty { get; } = InkReg(nameof(RampLowBrush));
    public Brush? RampMidBrush { get => (Brush?)GetValue(RampMidBrushProperty); set => SetValue(RampMidBrushProperty, value); }
    public static DependencyProperty RampMidBrushProperty { get; } = InkReg(nameof(RampMidBrush));

    private static DependencyProperty Reg(string name, Type type, object value) =>
        DependencyProperty.Register(name, type, typeof(PartViewport), new PropertyMetadata(value, (d, _) => ((PartViewport)d).Wake()));

    private static DependencyProperty InkReg(string name) =>
        DependencyProperty.Register(name, typeof(Brush), typeof(PartViewport), new PropertyMetadata(null, (d, _) => ((PartViewport)d).ReadInk()));

    // ===== state changes =====

    private void ReadInk()
    {
        static SKColor C(Brush? b) => b is SolidColorBrush { Color: var c } ? new SKColor(c.R, c.G, c.B, c.A) : SKColors.Empty;
        _ink = new PartInk(C(LineBrush), C(GroundBrush), C(AccentBrush), C(OnAccentBrush), C(BadBrush), C(MutedBrush),
            C(RampLowBrush), C(RampMidBrush), C(AccentBrush));
        Wake();
    }

    private ImmutableArray<PointStatus> Points => Status is ImmutableArray<PointStatus> a ? a : [];

    private void OnStatusChanged()
    {
        var s = Points;
        if (!s.IsDefaultOrEmpty) _field = StressModel.Evaluate(s);
        Wake();
    }

    // The prototype's setMode: leaving the photo scans the model in from the top (950 ms); returning scans it away (700 ms).
    private void OnModeChanged(ViewMode from, ViewMode to)
    {
        var reduced = ReducedMotion;
        if (from == ViewMode.Photo) { _scanDir = reduced ? 0 : 1; _scanDur = 950; }
        else if (to == ViewMode.Photo) { _scanDir = reduced ? 0 : -1; _scanDur = 700; }
        _scanStart = _clock.Elapsed.TotalMilliseconds;
        if (to != ViewMode.Photo) _drawMode = to;
        _drag = null; _hover = -1;
        _host.Background = to == ViewMode.Photo ? null : new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        IsTabStop = to != ViewMode.Photo;
        Wake();
    }

    // ===== input, read from the stage frame so the photo hotspots keep their own clicks =====

    // xaml-lint: allow codebehind - pointer drag, inertia and Skia invalidation have no XAML surface
    private void Attach()
    {
        _input = Parent as UIElement ?? this;
        _input.AddHandler(PointerMovedEvent, new PointerEventHandler(OnMoved), true);
        _input.AddHandler(PointerPressedEvent, new PointerEventHandler(OnPressed), true);
        _input.AddHandler(PointerReleasedEvent, new PointerEventHandler(OnReleased), true);
        _input.AddHandler(PointerExitedEvent, new PointerEventHandler(OnExited), true);
        _input.AddHandler(PointerWheelChangedEvent, new PointerEventHandler(OnWheel), true);
        ReadInk();
    }

    private void Detach()
    {
        _timer.Stop();
        if (_input is null) return;
        _input.RemoveHandler(PointerMovedEvent, new PointerEventHandler(OnMoved));
        _input.RemoveHandler(PointerPressedEvent, new PointerEventHandler(OnPressed));
        _input.RemoveHandler(PointerReleasedEvent, new PointerEventHandler(OnReleased));
        _input.RemoveHandler(PointerExitedEvent, new PointerEventHandler(OnExited));
        _input.RemoveHandler(PointerWheelChangedEvent, new PointerEventHandler(OnWheel));
        _input = null;
    }

    private (float X, float Y) At(PointerRoutedEventArgs e) { var p = e.GetCurrentPoint(this).Position; return ((float)p.X, (float)p.Y); }
    private static bool IsMouse(PointerRoutedEventArgs e) => e.Pointer.PointerDeviceType == Microsoft.UI.Input.PointerDeviceType.Mouse;

    private void OnPressed(object sender, PointerRoutedEventArgs e)
    {
        var p = At(e);
        if (Mode == ViewMode.Photo)
        {
            // Touch and pen have no hover: a tap places the X-ray lens and leaves it there.
            if (!IsMouse(e) && LoupeOn) { _lensTarget = p; _lensPinned = true; Wake(); }
            return;
        }
        _drag = (p.X, p.Y, false);
        _vYaw = _vPitch = 0;
        Focus(FocusState.Pointer);
        _input?.CapturePointer(e.Pointer);
    }

    private void OnMoved(object sender, PointerRoutedEventArgs e)
    {
        var p = At(e);
        if (Mode == ViewMode.Photo)
        {
            if (LoupeOn && e.Pointer.PointerDeviceType != Microsoft.UI.Input.PointerDeviceType.Touch) { _lensTarget = p; _lensPinned = false; Wake(); }
            return;
        }
        if (_drag is not { } d)
        {
            var hover = Nearest(p);
            if (hover != _hover) { _hover = hover; Wake(); }
            return;
        }
        double dx = p.X - d.X, dy = p.Y - d.Y;
        var moved = d.Moved || Math.Abs(dx) + Math.Abs(dy) > 3;
        if (!moved) return;
        _pose = _pose.Rotate(dx * 0.008, dy * 0.008);
        _vYaw = dx * 0.008; _vPitch = dy * 0.008;
        _drag = (p.X, p.Y, true);
        Wake();
    }

    private void OnReleased(object sender, PointerRoutedEventArgs e)
    {
        if (_drag is not { } d) return;
        _drag = null;
        _input?.ReleasePointerCapture(e.Pointer);
        if (ReducedMotion) _vYaw = _vPitch = 0;
        if (d.Moved) { Wake(); return; }
        var pick = Nearest(At(e));
        if (pick >= 0 && PickCommand?.CanExecute(pick) == true) PickCommand.Execute(pick);
    }

    private void OnExited(object sender, PointerRoutedEventArgs e)
    {
        if (!_lensPinned) { _lensTarget = null; Wake(); }
        if (_hover >= 0) { _hover = -1; Wake(); }
    }

    private void OnWheel(object sender, PointerRoutedEventArgs e)
    {
        if (Mode != ViewMode.Photo || !LoupeOn) return;
        _lensR = Math.Clamp(_lensR - e.GetCurrentPoint(this).Properties.MouseWheelDelta * 0.15f, 70, 220);
        e.Handled = true;
        Wake();
    }

    // Focused in the wireframe or stress view, arrows turn the model (prototype onCanvasKey) instead of stepping points.
    protected override void OnKeyDown(KeyRoutedEventArgs e)
    {
        const double step = 0.12;
        (double Yaw, double Pitch)? turn = Mode == ViewMode.Photo ? null : e.Key switch
        {
            Windows.System.VirtualKey.Left => (-step, 0),
            Windows.System.VirtualKey.Right => (step, 0),
            Windows.System.VirtualKey.Up => (0, -step),
            Windows.System.VirtualKey.Down => (0, step),
            _ => null,
        };
        if (turn is not { } t) { base.OnKeyDown(e); return; }
        _pose = _pose.Rotate(t.Yaw, t.Pitch);
        e.Handled = true;
        Wake();
    }

    private int Nearest((float X, float Y) p)
    {
        var best = -1; var bd = 30f * 30f;
        var px = _renderer.AnchorPx;
        for (var i = 0; i < px.Length; i++)
        {
            var q = (px[i].X - p.X) * (px[i].X - p.X) + (px[i].Y - p.Y) * (px[i].Y - p.Y);
            if (q < bd) { bd = q; best = i; }
        }
        return best;
    }

    // ===== frame clock: runs only while something moves =====

    private void Wake()
    {
        if (!_timer.IsEnabled) _timer.Start();
        Tick();
    }

    private void Tick()
    {
        var now = _clock.Elapsed.TotalMilliseconds;
        var moving = false;

        if (_drag is null && (Math.Abs(_vYaw) > 1e-4 || Math.Abs(_vPitch) > 1e-4))
        {
            _pose = _pose.Rotate(_vYaw, _vPitch); _vYaw *= 0.93; _vPitch *= 0.93; moving = true;
        }
        var load = LoadKn;
        if (ReducedMotion || Math.Abs(load - _liveLoad) < 0.05) _liveLoad = load; else { _liveLoad += (load - _liveLoad) * 0.2; moving = true; }

        if (_lensTarget is { } t && LoupeOn)
        {
            var l = _lens ?? t;
            _lens = ReducedMotion ? t : (l.X + (t.X - l.X) * 0.35f, l.Y + (t.Y - l.Y) * 0.35f);
            if (Math.Abs(_lens.Value.X - t.X) + Math.Abs(_lens.Value.Y - t.Y) > 0.5f) moving = true;
        }
        else _lens = null;

        var st = _scanDir != 0 ? Math.Min(1, (now - _scanStart) / _scanDur) : 1;
        var ease = st < 0.5 ? 4 * st * st * st : 1 - Math.Pow(-2 * st + 2, 3) / 2;
        var cut = _scanDir == 1 ? ease * PartRenderer.H : _scanDir == -1 ? (1 - ease) * PartRenderer.H : Mode == ViewMode.Photo ? 0 : PartRenderer.H;
        var scanning = _scanDir != 0 && st < 1;
        if (_scanDir != 0 && st >= 1) _scanDir = 0;
        if (scanning) moving = true;

        var pulse = 1.0;
        if (Mode == ViewMode.Stress && !ReducedMotion) { pulse = 0.65 + 0.35 * Math.Sin(now / 160); moving = true; }

        var frame = new PartFrame(_ink, _pose, Mode, _drawMode, (float)cut, scanning, _liveLoad, Points, Selected, _hover, _field,
            LoupeOn ? _lens : null, _lensR, pulse, UiScale());
        _gpu.Frame = frame;
        _gpu.Invalidate();
        if (_canvas is not null)
        {
            _canvas.Frame = frame;
            _canvas.GpuLive = _gpu.Live;
            _canvas.Invalidate();
        }
        // The GPU layer reports itself live only after its first frame: draw once more so the overlay drops its own lines.
        if (_gpu.Live != _wasLive) { _wasLive = _gpu.Live; moving = true; }
        if (!moving) _timer.Stop();
    }

    // Labels and strokes keep their on-screen size when the stage frame is scaled down (prototype uiScale, capped at 1.6).
    private float UiScale()
    {
        if (XamlRoot is null || ActualWidth <= 0) return 1;
        var shown = TransformToVisual(null).TransformBounds(new Rect(0, 0, ActualWidth, ActualHeight)).Width;
        return shown <= 0 ? 1 : (float)Math.Clamp(PartRenderer.W / shown, 1, 1.6);
    }

    private sealed partial class ViewportCanvas(PartRenderer renderer) : SKCanvasElement
    {
        public PartFrame? Frame { get; set; }

        /// <summary>True while the GPU layer underneath is drawing the model, so this layer draws only what sits on top of it.</summary>
        public bool GpuLive { get; set; }

        protected override void RenderOverride(SKCanvas canvas, Size area)
        {
            if (Frame is { } f) renderer.Render(canvas, f, GpuLive);
        }
    }
}
