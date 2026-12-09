using System.Runtime.CompilerServices;
using System.Collections.Immutable;
using Proof.Domain;
using Proof.Services;

namespace Proof.Presentation;

/// <summary>
/// The Inspect stage (SPEC Architecture Brief → Models): the empty state, step segments, view modes, the photo with its
/// hotspots and the point strip. It reads the workbench store and sends every change back to it (single writer).
/// </summary>
/// <param name="Align">Alignment of the overlay frame: around the photo, or across the whole GPU stage.</param>
public sealed record GpuView(bool On, bool Off, string Align);

public partial record InspectModel(INavigator Navigator, IWorkbench Bench, IClock Clock, IMotion Motion)
{
    /// <summary>Reduced motion for the part viewport: no scan sweep, inertia or pulse.</summary>
    public IFeed<bool> ReducedMotion => Feed.AsyncEnumerable(Motion.Watch);

    public IFeed<InspectView> View => Feed.AsyncEnumerable(Bench.Watch).Select(s =>
        new InspectView(s.Current is not null, WorkbenchView.Empty(s, DateOnly.FromDateTime(Clock.Now.LocalDateTime)), WorkbenchView.Stage(s), WorkbenchView.Queue(s)));

    /// <summary>The empty state's call to action: open the next unsigned part, or the records once the day is done.</summary>
    public async ValueTask Start(int part, CancellationToken ct)
    {
        if (part < 0)
        {
            await Navigator.NavigateRouteAsync(this, MainModel.Records, qualifier: Qualifiers.Nested, cancellation: ct);
            return;
        }
        Bench.Update(s => WorkbenchRules.OpenPart(s, part));
    }

    public ValueTask GoStep(int step) { Bench.Update(s => WorkbenchRules.GoStep(s, step)); return ValueTask.CompletedTask; }

    public ValueTask SetMode(ViewMode mode) { Bench.Update(s => WorkbenchRules.SetMode(s, mode)); return ValueTask.CompletedTask; }

    /// <summary>What the GPU stage draws: the workbench state as a Proof Lab scene frame.</summary>
    public IFeed<object> Scene => Feed.Combine(Feed.AsyncEnumerable(Bench.Watch), ReducedMotion).Select(t => (object)LabScene.From(t.Item1, t.Item2));

    /// <summary>Which stage the page shows: the GPU stage, or the photo with the SkiaSharp drawing when WebGPU could not start.</summary>
    public IFeed<GpuView> Gpu => Feed.AsyncEnumerable(WatchGpu).Select(off => new GpuView(!off, off, off ? "Center" : "Stretch"));

    private static async IAsyncEnumerable<bool> WatchGpu([EnumeratorCancellation] CancellationToken ct)
    {
        var hub = ProofLab.Services.RenderHub.Shared;
        var changes = System.Threading.Channels.Channel.CreateUnbounded<bool>();
        void Push() => changes.Writer.TryWrite(!hub.Stats.Available);
        hub.StatsChanged += Push;
        try
        {
            var last = !hub.Stats.Available;
            yield return last;
            await foreach (var off in changes.Reader.ReadAllAsync(ct))
                if (off != last) yield return last = off;
        }
        finally { hub.StatsChanged -= Push; }
    }

    public ValueTask MoveLamp(ProofLab.Core.Bench.Lamp lamp) { Bench.Update(s => WorkbenchRules.SetLamp(s, lamp.AzimuthDeg, lamp.ElevationDeg)); return ValueTask.CompletedTask; }

    public ValueTask ToggleTrace() { Bench.Update(WorkbenchRules.ToggleTrace); return ValueTask.CompletedTask; }

    /// <summary>The section slider. Two-way: the page moves it, the workbench stores it.</summary>
    public IState<double> SectionCut => State.Value(this, () => Bench.State.SectionCut).ForEach((mm, _) =>
    {
        if (Math.Abs(Bench.State.SectionCut - mm) >= 0.5) Bench.Update(s => WorkbenchRules.SetSectionCut(s, mm));
        return ValueTask.CompletedTask;
    });

    public ValueTask ToggleLoupe() { Bench.Update(WorkbenchRules.ToggleLoupe); return ValueTask.CompletedTask; }

    public ValueTask PickPoint(int point) { Bench.Update(s => WorkbenchRules.PickPoint(s, point)); return ValueTask.CompletedTask; }
}

/// <summary>
/// Records: the persisted inspections and audit trail, live from the workbench. Both feeds wait for the stored record to
/// load, so a storage failure lands in the FeedView error state and Retry loads again.
/// </summary>
public partial record RecordsModel(IWorkbench Bench)
{
    public IListFeed<RecordRow> Rows => ListFeed.AsyncEnumerable(ct => Live(WorkbenchView.Records, ct));

    public IListFeed<AuditEvent> Events => ListFeed.AsyncEnumerable(ct => Live(s => s.Events, ct));

    private async IAsyncEnumerable<IImmutableList<T>> Live<T>(Func<WorkbenchState, IImmutableList<T>> project, [EnumeratorCancellation] CancellationToken ct)
    {
        await Bench.EnsureLoadedAsync().WaitAsync(ct);
        IImmutableList<T>? last = null;
        await foreach (var s in Bench.Watch(ct))
        {
            var next = project(s);
            // The workbench emits on every change (toasts, the load ramp); only a different list reaches the page.
            if (last is null || !next.SequenceEqual(last)) yield return last = next;
        }
    }
}

public partial record ToolsModel(IToolCalibrationService Calibration)
{
    public IListFeed<ToolStatus> Tools => ListFeed.Async(Calibration.GetToolsAsync);
}
