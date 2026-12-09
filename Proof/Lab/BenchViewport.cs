using System.Diagnostics;
using System.Numerics;
using System.Windows.Input;
using Microsoft.UI.Xaml.Input;
using ProofLab.Core.Bench;
using ProofLab.Core.Geometry;
using ProofLab.Core.Rendering;
using ProofLab.Services;
using Silk.NET.Core.Native;
using Silk.NET.WebGPU;
using Uno.WinUI.Graphics3DWebGpu;
using Windows.System;

namespace ProofLab.Rendering;

/// <summary>What the overlay labels need: where the lens and the scan line are, in layout pixels, and what they say.</summary>
/// <param name="ScanDown">True when the scan line travels down, so the part above it is already the new view.</param>
public sealed record ScopeInfo(Windows.Foundation.Point? Lens, double LensRadius, string LensLabel, double? ScanY, bool ScanDown, string ScanLabel, string ViewLabel);

/// <summary>A surface point the Mark tool hit.</summary>
public sealed record PickHit(Vector3 Position, Vector3 Normal, PartGroup Group);

// xaml-lint: allow codebehind - WebGpuCanvasElement subclass: WebGPU rendering and camera input have no XAML surface.
/// <summary>
/// The 3D bench: the part on the app's WebGPU device. The UI thread owns the camera and input and publishes one
/// immutable <see cref="Shared"/> snapshot; <c>RenderOverride</c> reads only that snapshot, so the two never share
/// mutable state. Renders on demand: a frame is requested when the scene, the camera or the theme changes, and while
/// the path tracer converges or a camera move eases.
/// </summary>
public sealed unsafe partial class BenchViewport : WebGpuCanvasElement
{
    private const double MoveMs = 280;
    private static readonly Lazy<Bvh> Picking = new(() => Bvh.Build(AnchorMesh.Shared));

    /// <summary>What the render thread draws. Replaced whole, never mutated.</summary>
    private sealed record Shared(SceneFrame Frame, OrbitCamera From, OrbitCamera To, long MoveStart, SceneInk Ink, bool Dragging, int Force, Lens Lens, Scan Scan);

    /// <summary>The X-ray lens as drawn: centre as a fraction of the element, radius as a fraction of its height.</summary>
    private readonly record struct Lens(bool On, float X, float Y, float R);

    /// <summary>A scan between two view modes: when it started, how long it runs, which way and what it replaces.</summary>
    private readonly record struct Scan(long Start, double Ms, int Dir, ViewMode From, long Number)
    {
        public bool Running => Start != 0 && Stopwatch.GetElapsedTime(Start).TotalMilliseconds < Ms;

        /// <summary>Eased progress 0..1 (the prototype's ease-in-out cubic); negative once the scan is over.</summary>
        public float Progress
        {
            get
            {
                if (Start == 0) return -1;
                var t = Stopwatch.GetElapsedTime(Start).TotalMilliseconds / Ms;
                if (t >= 1) return -1;
                return (float)(t < 0.5 ? 4 * t * t * t : 1 - Math.Pow(-2 * t + 2, 3) / 2);
            }
        }
    }

    private readonly DispatcherTimer _moveTimer = new() { Interval = TimeSpan.FromMilliseconds(16) };
    private volatile Shared _shared = new(new SceneFrame(new BenchSnapshot(BenchRules.Fresh(), null, RenderStats.Starting, LabSettings.Default)),
        OrbitCamera.Home, OrbitCamera.Home, 0, default, false, 0, default, default);
    private readonly DispatcherTimer _scopeTimer = new() { Interval = TimeSpan.FromMilliseconds(16) };
    private (double X, double Y)? _lensTarget, _lensAt;
    private double _lensRadius = 120;
    private bool _lensPinned;
    private long _scanCount;

    /// <summary>Slows every scan by this factor, so a headless capture on a software rasteriser can catch one mid-way (<c>PROOFLAB_SCAN_STRETCH</c>).</summary>
    private static readonly double ScanStretch =
        double.TryParse(Environment.GetEnvironmentVariable("PROOFLAB_SCAN_STRETCH"), System.Globalization.CultureInfo.InvariantCulture, out var k) && k > 0 ? k : 1;
    private Gpu? _gpu;
    private SceneRenderer? _renderer;
    private string _adapter = "";
    private string _error = "";
    private long _lastFrame, _lastReport;
    private double _frameMs;
    private TaskCompletionSource<TraceImage?>? _capture;
    private bool _captureRequested;
    private (Windows.Foundation.Point At, bool Right, bool Moved)? _drag;
    private int _cameraReset = -1, _focusRequest;

    public BenchViewport()
    {
        IsTabStop = true;
        UseSystemFocusVisuals = true;
        Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        PointerPressed += OnPointerPressed;
        PointerMoved += OnPointerMoved;
        PointerReleased += OnPointerReleased;
        PointerCaptureLost += (_, _) => EndDrag();
        PointerExited += (_, _) => { if (!_lensPinned && _drag is null) { _lensTarget = null; WakeScope(); } };
        _scopeTimer.Tick += (_, _) => TickScope();
        PointerWheelChanged += OnWheel;
        DoubleTapped += (_, _) => MoveTo(HomeCamera);
        KeyDown += OnKeyDown;
        ActualThemeChanged += (_, _) => ReadInk();
        _moveTimer.Tick += (_, _) =>
        {
            CameraChanged?.Invoke(this, EventArgs.Empty);
            if (!Moving(_shared)) _moveTimer.Stop();
        };
        Loaded += (_, _) =>
        {
            if (Hub is { } hub) hub.Certificate = CaptureAsync;
            ReadInk();
        };
        SizeChanged += (_, _) =>
        {
            _layoutHeight = (float)ActualHeight;
            WakeScope();
            // Until the user moves the camera, keep the whole part in frame as the pane changes shape.
            if (!_userCamera) SetCamera(HomeCamera, fromUser: false);
        };
        Unloaded += (_, _) =>
        {
            _moveTimer.Stop();
            _scopeTimer.Stop();
            if (Hub is { } hub && hub.Certificate == CaptureAsync) hub.Certificate = null;
            _capture?.TrySetResult(null);
        };
    }

    private static IRenderHub? Hub => RenderHub.Shared;

    /// <summary>Raised on the UI thread whenever the camera moves, so overlays can re-project.</summary>
    public event EventHandler? CameraChanged;

    /// <summary>Raised on the UI thread whenever the lens or the scan line moves.</summary>
    public event EventHandler? ScopeChanged;

    /// <summary>The lens and scan line as drawn right now, for the label overlay.</summary>
    public ScopeInfo Scope
    {
        get
        {
            var s = _shared;
            var frame = s.Frame;
            double w = ActualWidth, h = ActualHeight;
            Windows.Foundation.Point? lens = null;
            var lensLabel = "";
            if (s.Lens.On && frame.HasUnit && w > 1)
            {
                lens = new Windows.Foundation.Point(s.Lens.X * w, s.Lens.Y * h);
                // The lens diameter in millimetres at the camera's focus distance.
                var mm = 2 * s.Lens.R * 2 * Camera.Distance * MathF.Tan(OrbitCamera.FovY / 2);
                lensLabel = frame.Mode == ViewMode.Wire ? $"SURFACE · {mm:0} mm" : $"X-RAY · {mm:0} mm";
            }
            double? scanY = null;
            var scanLabel = "";
            if (s.Scan.Progress is >= 0 and var p && frame.HasUnit)
            {
                scanY = (s.Scan.Dir > 0 ? p : 1 - p) * h;
                scanLabel = $"SCAN {p * 100:0}% · {(frame.Mode == ViewMode.Wire ? "VECTORIZING" : "RESOLVING")}";
            }
            var view = frame is { HasUnit: true, Mode: ViewMode.Wire } ? $"WIREFRAME · {AnchorMesh.Shared.EdgeCount:N0} EDGES" : "";
            return new ScopeInfo(lens, s.Lens.R * h, lensLabel, scanY, s.Scan.Dir > 0, scanLabel, view);
        }
    }

    /// <summary>Places the lens from a script or a test: fractions of the element, radius in layout pixels. Pins it there.</summary>
    public void PlaceLens(double x, double y, double radius)
    {
        _lensRadius = Math.Clamp(radius, 70, 220);
        _lensTarget = _lensAt = (x * ActualWidth, y * ActualHeight);
        _lensPinned = true;
        WakeScope();
    }

    // ---------- inputs ----------

    /// <summary>The <see cref="SceneFrame"/> to draw (typed object so the MVUX feed binds without conversion).</summary>
    public object? Frame { get => GetValue(FrameProperty); set => SetValue(FrameProperty, value); }
    public static DependencyProperty FrameProperty { get; } = DependencyProperty.Register(nameof(Frame), typeof(object), typeof(BenchViewport),
        new PropertyMetadata(null, (d, e) => ((BenchViewport)d).OnFrame(e.NewValue as SceneFrame)));

    /// <summary>Runs with a <see cref="PickHit"/> when the Mark tool clicks the part.</summary>
    public ICommand? PickCommand { get => (ICommand?)GetValue(PickCommandProperty); set => SetValue(PickCommandProperty, value); }
    public static DependencyProperty PickCommandProperty { get; } = DependencyProperty.Register(nameof(PickCommand), typeof(ICommand), typeof(BenchViewport), new PropertyMetadata(null));

    /// <summary>Runs with the new <see cref="Lamp"/> while the Lamp tool drags.</summary>
    public ICommand? LampCommand { get => (ICommand?)GetValue(LampCommandProperty); set => SetValue(LampCommandProperty, value); }
    public static DependencyProperty LampCommandProperty { get; } = DependencyProperty.Register(nameof(LampCommand), typeof(ICommand), typeof(BenchViewport), new PropertyMetadata(null));

    // Theme role brushes, bound with {ThemeResource}; the shaders never pick a colour themselves.
    public Brush? GroundBrush { get => (Brush?)GetValue(GroundBrushProperty); set => SetValue(GroundBrushProperty, value); }
    public static DependencyProperty GroundBrushProperty { get; } = Ink(nameof(GroundBrush));
    public Brush? AccentBrush { get => (Brush?)GetValue(AccentBrushProperty); set => SetValue(AccentBrushProperty, value); }
    public static DependencyProperty AccentBrushProperty { get; } = Ink(nameof(AccentBrush));
    public Brush? BadBrush { get => (Brush?)GetValue(BadBrushProperty); set => SetValue(BadBrushProperty, value); }
    public static DependencyProperty BadBrushProperty { get; } = Ink(nameof(BadBrush));
    public Brush? CautionBrush { get => (Brush?)GetValue(CautionBrushProperty); set => SetValue(CautionBrushProperty, value); }
    public static DependencyProperty CautionBrushProperty { get; } = Ink(nameof(CautionBrush));
    public Brush? TextBrush { get => (Brush?)GetValue(TextBrushProperty); set => SetValue(TextBrushProperty, value); }
    public static DependencyProperty TextBrushProperty { get; } = Ink(nameof(TextBrush));

    private static DependencyProperty Ink(string name) =>
        DependencyProperty.Register(name, typeof(Brush), typeof(BenchViewport), new PropertyMetadata(null, (d, _) => ((BenchViewport)d).ReadInk()));

    private void ReadInk()
    {
        static Vector3 Linear(Brush? brush)
        {
            if (brush is not SolidColorBrush { Color: var c }) return new Vector3(0.5f);
            static float L(byte v) { var s = v / 255f; return s <= 0.04045f ? s / 12.92f : MathF.Pow((s + 0.055f) / 1.055f, 2.4f); }
            return new Vector3(L(c.R), L(c.G), L(c.B));
        }
        Publish(_shared with { Ink = new SceneInk(Linear(GroundBrush), Linear(AccentBrush), Linear(BadBrush), Linear(CautionBrush), Linear(TextBrush)) });
    }

    private void OnFrame(SceneFrame? frame)
    {
        if (frame is null) return;
        var before = _shared.Frame;
        var next = _shared with { Frame = frame };
        if (frame.HasUnit && before.HasUnit && frame.Unit == before.Unit && frame.Mode != before.Mode && !frame.Settings.ReducedMotion)
        {
            // The prototype's setMode: the wireframe scans in from the top, and scans away upward when it leaves.
            var (ms, dir) = frame.Mode == ViewMode.Wire ? (950.0, 1) : before.Mode == ViewMode.Wire ? (700.0, -1) : (500.0, 1);
            next = next with { Scan = new Scan(Stopwatch.GetTimestamp(), ms * ScanStretch, dir, before.Mode, ++_scanCount) };
        }
        if (frame.Tool != before.Tool || frame.HasUnit != before.HasUnit)
        {
            if (frame.Tool != Tool.Lens) { _lensTarget = _lensAt = null; _lensPinned = false; }
            _shared = next;
            next = next with { Lens = LensNow() };
        }
        _scopeTimer.Start();
        if (frame.CameraReset != _cameraReset)
        {
            // A new unit or an explicit reset: ease home (or snap, with reduced motion).
            var first = _cameraReset < 0;
            _cameraReset = frame.CameraReset;
            Publish(next);
            if (!first) MoveTo(HomeCamera);
            _focusRequest = frame.FocusRequest;
            return;
        }
        Publish(next);
        if (frame.FocusRequest != _focusRequest)
        {
            _focusRequest = frame.FocusRequest;
            if (frame.FocusPoint is { } point) FocusOn(point);
        }
    }

    private void Publish(Shared next)
    {
        _shared = next;
        Invalidate();
    }

    // ---------- camera ----------

    private static bool Moving(Shared s) => s.MoveStart != 0 && Stopwatch.GetElapsedTime(s.MoveStart).TotalMilliseconds < MoveMs;

    private static OrbitCamera CameraOf(Shared s)
    {
        if (s.MoveStart == 0) return s.To;
        var t = (float)Math.Clamp(Stopwatch.GetElapsedTime(s.MoveStart).TotalMilliseconds / MoveMs, 0, 1);
        // EaseSmooth-like: fast out, long settle.
        var eased = 1 - MathF.Pow(1 - t, 4);
        return t >= 1 ? s.To : OrbitCamera.Lerp(s.From, s.To, eased);
    }

    private OrbitCamera HomeCamera => OrbitCamera.HomeFor(ActualHeight > 1 ? (float)(ActualWidth / ActualHeight) : 1.5f);

    /// <summary>The camera as drawn right now.</summary>
    public OrbitCamera Camera => CameraOf(_shared);

    /// <summary>Where a world point sits in this element, in layout pixels; null when it is behind the camera.</summary>
    public Windows.Foundation.Point? Project(Vector3 world)
    {
        if (ActualWidth < 1 || ActualHeight < 1) return null;
        return Camera.Project(world, (float)(ActualWidth / ActualHeight)) is { } p ? new Windows.Foundation.Point(p.X * ActualWidth, p.Y * ActualHeight) : null;
    }

    /// <summary>Eases the camera to a new pose; snaps when reduced motion is on.</summary>
    public void MoveTo(OrbitCamera target)
    {
        var s = _shared;
        var reduced = s.Frame.Settings.ReducedMotion;
        _userCamera = target != HomeCamera;
        Publish(s with { From = CameraOf(s), To = target, MoveStart = reduced ? 0 : Stopwatch.GetTimestamp() });
        if (!reduced) _moveTimer.Start();
        CameraChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Brings a surface point to the centre of the view.</summary>
    public void FocusOn(Vector3 point) => MoveTo(Camera.Focus(point));

    private bool _userCamera;
    private OrbitCamera? _beforeCapture;

    /// <summary>The element's layout height, written on the UI thread and read by the render thread for the pixel scale.</summary>
    private volatile float _layoutHeight;
    private float ActualHeightAtRender => _layoutHeight;

    private void SetCamera(OrbitCamera camera, bool fromUser = true)
    {
        _userCamera = fromUser;
        Publish(_shared with { From = camera, To = camera, MoveStart = 0 });
        CameraChanged?.Invoke(this, EventArgs.Empty);
    }

    // ---------- pointer and keys ----------

    private void OnPointerPressed(object sender, PointerRoutedEventArgs e)
    {
        if (_capture is not null) return;
        var point = e.GetCurrentPoint(this);
        // Touch and pen have no hover: a tap places the lens and leaves it there.
        if (_shared.Frame.Tool == Tool.Lens && e.Pointer.PointerDeviceType != Microsoft.UI.Input.PointerDeviceType.Mouse)
        {
            _lensTarget = (point.Position.X, point.Position.Y);
            _lensPinned = true;
            WakeScope();
        }
        _drag = (point.Position, point.Properties.IsRightButtonPressed || point.Properties.IsMiddleButtonPressed, false);
        CapturePointer(e.Pointer);
        Focus(FocusState.Pointer);
        Publish(_shared with { Dragging = true });
        e.Handled = true;
    }

    private void OnPointerMoved(object sender, PointerRoutedEventArgs e)
    {
        var at = e.GetCurrentPoint(this).Position;
        if (_shared.Frame.Tool == Tool.Lens && e.Pointer.PointerDeviceType != Microsoft.UI.Input.PointerDeviceType.Touch)
        {
            _lensTarget = (at.X, at.Y);
            _lensPinned = false;
            WakeScope();
        }
        if (_drag is not { } drag) return;
        double dx = at.X - drag.At.X, dy = at.Y - drag.At.Y;
        if (!drag.Moved && Math.Abs(dx) + Math.Abs(dy) < 4) return;
        _drag = (at, drag.Right, true);
        var frame = _shared.Frame;
        if (drag.Right)
        {
            SetCamera(Camera.Pan((float)(dx / Math.Max(ActualHeight, 1)), (float)(dy / Math.Max(ActualHeight, 1))));
        }
        else if (frame.Tool == Tool.Lamp)
        {
            var lamp = frame.Lamp;
            var next = lamp with { AzimuthDeg = lamp.AzimuthDeg - dx * 0.35, ElevationDeg = lamp.ElevationDeg + dy * 0.25 };
            if (LampCommand?.CanExecute(next) == true) LampCommand.Execute(next);
        }
        else
        {
            SetCamera(Camera.Orbit((float)(-dx * 0.008), (float)(dy * 0.006)));
        }
        e.Handled = true;
    }

    private void OnPointerReleased(object sender, PointerRoutedEventArgs e)
    {
        if (_drag is { Moved: false, Right: false } click && _shared.Frame is { Tool: Tool.Mark, HasUnit: true })
        {
            var (origin, direction) = Camera.Ray((float)(click.At.X / ActualWidth), (float)(click.At.Y / ActualHeight), (float)(ActualWidth / ActualHeight));
            if (Picking.Value.Raycast(origin, direction) is { } hit)
            {
                var pick = new PickHit(hit.Point, hit.Normal, hit.Group);
                if (PickCommand?.CanExecute(pick) == true) PickCommand.Execute(pick);
            }
        }
        ReleasePointerCapture(e.Pointer);
        EndDrag();
        e.Handled = true;
    }

    private void EndDrag()
    {
        if (_drag is null) return;
        _drag = null;
        Publish(_shared with { Dragging = false });
    }

    private void OnWheel(object sender, PointerRoutedEventArgs e)
    {
        if (_capture is not null) return;
        var delta = e.GetCurrentPoint(this).Properties.MouseWheelDelta;
        if (_shared.Frame.Tool == Tool.Lens && e.KeyModifiers.HasFlag(Windows.System.VirtualKeyModifiers.Shift))
        {
            // Shift+wheel sizes the lens; the plain wheel keeps zooming, so the lens never takes the camera away.
            _lensRadius = Math.Clamp(_lensRadius + delta * 0.15, 70, 220);
            WakeScope();
            e.Handled = true;
            return;
        }
        SetCamera(Camera.Zoom(MathF.Pow(0.88f, delta / 120f)));
        e.Handled = true;
    }

    private void OnKeyDown(object sender, KeyRoutedEventArgs e)
    {
        const float Step = 0.09f;
        OrbitCamera? next = e.Key switch
        {
            VirtualKey.Left => Camera.Orbit(Step, 0), VirtualKey.Right => Camera.Orbit(-Step, 0),
            VirtualKey.Up => Camera.Orbit(0, Step), VirtualKey.Down => Camera.Orbit(0, -Step),
            VirtualKey.Add or (VirtualKey)187 => Camera.Zoom(0.88f), VirtualKey.Subtract or (VirtualKey)189 => Camera.Zoom(1 / 0.88f),
            _ => null,
        };
        if (_shared.Frame.Tool == Tool.Lens && e.Key is (VirtualKey)219 or (VirtualKey)221)
        {
            // [ and ] size the lens from the keyboard.
            _lensRadius = Math.Clamp(_lensRadius + (e.Key == (VirtualKey)221 ? 15 : -15), 70, 220);
            WakeScope();
            e.Handled = true;
            return;
        }
        if (e.Key == VirtualKey.Home) { MoveTo(HomeCamera); e.Handled = true; }
        else if (next is not null) { SetCamera(next); e.Handled = true; }
    }

    // ---------- lens and scan ----------

    /// <summary>The lens for the current tool: at its eased position, or at the centre when no pointer is over the part.</summary>
    private Lens LensNow()
    {
        var frame = _shared.Frame;
        if (frame.Tool != Tool.Lens || !frame.HasUnit || ActualWidth < 2 || ActualHeight < 2) return default;
        var at = _lensAt ?? (ActualWidth / 2, ActualHeight / 2);
        return new Lens(true, (float)(at.X / ActualWidth), (float)(at.Y / ActualHeight), (float)(_lensRadius / ActualHeight));
    }

    private void WakeScope()
    {
        _scopeTimer.Start();
        TickScope();
    }

    /// <summary>Eases the lens toward the pointer and keeps the overlay labels in step with the scan. Runs only while something moves.</summary>
    private void TickScope()
    {
        var s = _shared;
        var moving = s.Scan.Running;
        if (s.Frame.Tool == Tool.Lens)
        {
            var target = _lensTarget ?? (ActualWidth / 2, ActualHeight / 2);
            var at = _lensAt ?? target;
            var reduced = s.Frame.Settings.ReducedMotion;
            at = reduced ? target : (at.X + (target.X - at.X) * 0.35, at.Y + (target.Y - at.Y) * 0.35);
            if (Math.Abs(at.X - target.X) + Math.Abs(at.Y - target.Y) > 0.5) moving = true; else at = target;
            _lensAt = at;
        }
        var lens = LensNow();
        if (lens != s.Lens) Publish(_shared with { Lens = lens });
        else if (moving) Invalidate();
        ScopeChanged?.Invoke(this, EventArgs.Empty);
        if (!moving) _scopeTimer.Stop();
    }

    // ---------- certificate ----------

    /// <summary>Path-traces the current view to <paramref name="samples"/> and returns the linear image.</summary>
    public Task<TraceImage?> CaptureAsync(int samples)
    {
        if (_renderer is null || _capture is not null) return Task.FromResult<TraceImage?>(null);
        _capture = new TaskCompletionSource<TraceImage?>(TaskCreationOptions.RunContinuationsAsynchronously);
        _captureRequested = false;
        // Every certificate is traced from the same pose (the home view for this pane), so two certificates compare.
        // The inspector's own camera comes back when the image has been read.
        var s = _shared;
        _beforeCapture = CameraOf(s);
        var pose = HomeCamera;
        Publish(s with { From = pose, To = pose, MoveStart = 0, Force = Math.Max(1, samples) });
        CameraChanged?.Invoke(this, EventArgs.Empty);
        _ = _capture.Task.ContinueWith(_ => DispatcherQueue.TryEnqueue(() =>
        {
            if (_beforeCapture is not { } camera) return;
            _beforeCapture = null;
            SetCamera(camera, _userCamera);
        }), TaskScheduler.Default);
        return _capture.Task;
    }

    // ---------- WebGpuCanvasElement ----------

    protected override void Init(WebGpuCanvasContext context)
    {
        _gpu = new Gpu(context.Api, context.Device, context.Queue);
        _adapter = AdapterName(context);
        try
        {
            _renderer = new SceneRenderer(_gpu)
            {
                ReadbackFailed = () =>
                {
                    var capture = _capture;
                    _capture = null;
                    _shared = _shared with { Force = 0 };
                    capture?.TrySetResult(null);
                },
                ReadbackReady = image =>
                {
                    var capture = _capture;
                    _capture = null;
                    _shared = _shared with { Force = 0 };
                    capture?.TrySetResult(image);
                },
            };
        }
        catch (Exception ex)
        {
            _error = ex.Message;
        }
        if (_gpu.Errors.Count > 0)
        {
            _error = _gpu.Errors[0];
            foreach (var e in _gpu.Errors) Console.WriteLine($"[prooflab] GPU init: {e}");
            _renderer = null;
        }
        Console.WriteLine($"[prooflab] viewport ready: adapter '{_adapter}', target {context.TargetFormat}, {AnchorMesh.Shared.TriangleCount} triangles{(_error.Length > 0 ? ", ERROR" : "")}");
        Report(context, 0);
    }

    protected override void RenderOverride(WebGpuCanvasContext context)
    {
        if (_renderer is not { } renderer || _gpu is not { } gpu || context.PixelWidth < 2 || context.PixelHeight < 2) return;
        var s = _shared;
        var start = Stopwatch.GetTimestamp();
        var moving = Moving(s);
        var more = false;
        var scan = s.Scan.Progress;
        var scale = ActualHeightAtRender > 1 ? (float)(context.PixelHeight / ActualHeightAtRender) : 1f;
        var scope = new ScopeView(s.Lens.On, s.Lens.X, s.Lens.Y, s.Lens.R, scan, s.Scan.Dir, s.Scan.From, s.Scan.Number, scale);
        gpu.Guard("frame", () => more = renderer.Render(s.Frame, CameraOf(s), s.Ink, context.TargetView, context.TargetFormat,
            context.PixelWidth, context.PixelHeight, moving || s.Dragging, s.Force, scope));
        if (scan >= 0) more = true;
        if (gpu.Errors.Count > 0)
        {
            _error = gpu.Errors[0];
            Console.WriteLine($"[prooflab] GPU frame: {_error}");
            gpu.Errors.Clear();
            _renderer = null;
            _capture?.TrySetResult(null);
            Report(context, 0);
            return;
        }

        if (s.Force > 0 && !_captureRequested && renderer.Samples >= s.Force)
        {
            _captureRequested = true;
            renderer.RequestReadback();
            more = true;
        }

        var now = Stopwatch.GetTimestamp();
        var interval = Stopwatch.GetElapsedTime(_lastFrame, now).TotalMilliseconds;
        _frameMs = interval < 250 ? interval : Stopwatch.GetElapsedTime(start, now).TotalMilliseconds;
        _lastFrame = now;
        if (Stopwatch.GetElapsedTime(_lastReport, now).TotalMilliseconds > 250 || !more)
        {
            _lastReport = now;
            Report(context, renderer.Samples);
        }
        if (more || moving) Invalidate();
    }

    private void Report(WebGpuCanvasContext context, int samples)
    {
        var (w, h) = _renderer?.InternalSize ?? (0, 0);
        Hub?.Report(new RenderStats(true, _adapter, Math.Round(_frameMs, 1), w, h, samples, AnchorMesh.Shared.TriangleCount, _error));
    }

    protected override void OnDestroy(WebGpuCanvasContext context)
    {
        _renderer?.Dispose();
        _renderer = null;
        _gpu?.Dispose();
        _gpu = null;
    }

    protected override void OnWebGpuUnavailable()
    {
        Console.WriteLine("[prooflab] WebGPU backend unavailable: the 3D bench is off");
        Hub?.Report(RenderStats.Starting with { Available = false });
    }

    private static string AdapterName(WebGpuCanvasContext context)
    {
        try
        {
            if (context.Adapter == null) return "browser";
            AdapterProperties properties = default;
            context.Api.AdapterGetProperties(context.Adapter, &properties);
            return SilkMarshal.PtrToString((nint)properties.Name) ?? "";
        }
        catch (Exception)
        {
            return "";
        }
    }
}
