using Proof.Rendering;
using ProofLab.Rendering;
using Uno.WinUI.Graphics3DWebGpu;

namespace Proof.Controls;

/// <summary>
/// The GPU layer of the part stage: sits between the photo and the SkiaSharp overlay and draws the model through
/// <see cref="StageRenderer"/>. It needs the WebGPU backend; with any other backend it draws nothing, reports
/// <see cref="Live"/> as false, and <see cref="PartRenderer"/> keeps drawing the model as lines, as it always has.
/// </summary>
internal sealed unsafe partial class StageCanvas : WebGpuCanvasElement
{
    private Gpu? _gpu;
    private StageRenderer? _renderer;
    private volatile PartFrame? _frame;
    private volatile bool _live;

    /// <summary>True once the GPU layer has drawn the model without a validation error.</summary>
    public bool Live => _live;

    /// <summary>The frame to draw. Set on the UI thread; follow with <c>Invalidate()</c>.</summary>
    public PartFrame? Frame { get => _frame; set => _frame = value; }

    protected override void Init(WebGpuCanvasContext context)
    {
        _gpu = new Gpu(context.Api, context.Device, context.Queue);
        _gpu.Guard("stage init", () => _renderer = new StageRenderer(_gpu));
    }

    protected override void RenderOverride(WebGpuCanvasContext context)
    {
        if (_gpu is not { } gpu || _renderer is not { } renderer || _frame is not { } frame) return;
        gpu.Guard("stage frame", () => renderer.Render(frame, context.TargetView, context.TargetFormat, context.PixelWidth, context.PixelHeight));
        if (gpu.Errors.Count > 0)
        {
            // A validation error means this device cannot run the stage: say why once, and hand the model back to SkiaSharp.
            Console.WriteLine($"[proof] GPU stage off: {gpu.Errors[0]}");
            gpu.Errors.Clear();
            _live = false;
            _renderer = null;
            return;
        }
        _live = true;
    }

    protected override void OnDestroy(WebGpuCanvasContext context)
    {
        _live = false;
        _renderer?.Dispose();
        _renderer = null;
        _gpu?.Dispose();
        _gpu = null;
    }

    protected override void OnWebGpuUnavailable() => _live = false;
}
