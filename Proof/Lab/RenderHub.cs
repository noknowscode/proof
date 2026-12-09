using ProofLab.Core.Bench;
using ProofLab.Rendering;

namespace ProofLab.Services;

/// <summary>
/// The bridge between the viewport's render thread and the rest of the app: frame statistics flow out, certificate
/// requests flow in. Safe to call from any thread.
/// </summary>
public interface IRenderHub
{
    RenderStats Stats { get; }
    event Action? StatsChanged;
    void Report(RenderStats stats);

    /// <summary>Set by the live viewport: path-traces the current view to the given sample count and returns the image.</summary>
    Func<int, Task<TraceImage?>>? Certificate { get; set; }
}

public sealed class RenderHub : IRenderHub
{
    /// <summary>One viewport, one hub: the stage reports here and the Inspect model reads it.</summary>
    public static RenderHub Shared { get; } = new();

    private RenderStats _stats = RenderStats.Starting;

    public RenderStats Stats => _stats;
    public event Action? StatsChanged;
    public Func<int, Task<TraceImage?>>? Certificate { get; set; }

    public void Report(RenderStats stats)
    {
        if (stats == _stats) return;
        _stats = stats;
        StatsChanged?.Invoke();
    }
}
