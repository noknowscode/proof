using Proof.Domain;
using Proof.Services;

namespace Proof.Presentation;

public partial record InspectModel(IWorkOrderService WorkOrders)
{
    public IFeed<WorkOrder> WorkOrder => Feed.Async(WorkOrders.GetWorkOrderAsync);

    /// <summary>One inspection per part on the work order. Commands are the only writer (SPEC: single writer).</summary>
    public IListState<Inspection> Parts => ListState<Inspection>.Value(this, () => [InspectionRules.Fresh(), InspectionRules.Fresh()]);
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
