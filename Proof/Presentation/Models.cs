using Proof.Domain;
using Proof.Services;

namespace Proof.Presentation;

/// <summary>
/// The Inspect stage (SPEC Architecture Brief → Models): the empty state, step segments, view modes, the photo with its
/// hotspots and the point strip. It reads the workbench store and sends every change back to it (single writer).
/// </summary>
public partial record InspectModel(INavigator Navigator, IWorkbench Bench, IClock Clock, IMotion Motion)
{
    /// <summary>Reduced motion for the part viewport: no scan sweep, inertia or pulse.</summary>
    public IFeed<bool> ReducedMotion => Feed.AsyncEnumerable(Motion.Watch);

    public IFeed<InspectView> View => Feed.AsyncEnumerable(Bench.Watch).Select(s =>
        new InspectView(s.Current is not null, WorkbenchView.Empty(s, DateOnly.FromDateTime(Clock.Now.LocalDateTime)), WorkbenchView.Stage(s)));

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

    public ValueTask ToggleLoupe() { Bench.Update(WorkbenchRules.ToggleLoupe); return ValueTask.CompletedTask; }

    public ValueTask PickPoint(int point) { Bench.Update(s => WorkbenchRules.PickPoint(s, point)); return ValueTask.CompletedTask; }
}

public partial record RecordsModel
{
    public IListFeed<RecordRow> Rows => ListFeed.Async(async ct =>
    {
        await Task.Delay(150, ct);
        return Catalog.Points.Select((p, i) => new RecordRow($"{i + 1:00}", p.Title, $"{p.Nominal:0.00} ±{p.Tolerance:0.00}", p.Tool)).ToImmutableList();
    });
}

public sealed record RecordRow(string Number, string Title, string Spec, string Tool);

public partial record ToolsModel(IToolCalibrationService Calibration)
{
    public IListFeed<ToolStatus> Tools => ListFeed.Async(Calibration.GetToolsAsync);
}
