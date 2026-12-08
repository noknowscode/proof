using Proof.Domain;

namespace Proof.Services;

public interface IClock
{
    DateTimeOffset Now { get; }
    DateOnly Today => DateOnly.FromDateTime(Now.LocalDateTime);
}

public sealed class SystemClock : IClock
{
    public DateTimeOffset Now => DateTimeOffset.Now;
}

/// <summary>Calibration windows for the tools that take readings. Simulated: data comes from the catalogue.</summary>
public interface IToolCalibrationService
{
    ValueTask<ImmutableList<ToolStatus>> GetToolsAsync(CancellationToken ct);
}

public sealed partial record ToolStatus(string Id, string Name, string Use, DateOnly Calibrated, DateOnly Due, int DaysLeft, double WindowLeft, bool DueSoon)
{
    public bool InCalibration => !DueSoon;
    public string State => DueSoon ? $"DUE IN {DaysLeft} DAYS" : $"IN CAL · {DaysLeft} DAYS";
    public string CalibratedText => $"CAL {Calibrated:MMM dd, yyyy}".ToUpperInvariant();
    public string DueText => $"DUE {Due:MMM dd, yyyy}".ToUpperInvariant();
}

public sealed class ToolCalibrationService(IClock clock) : IToolCalibrationService
{
    public async ValueTask<ImmutableList<ToolStatus>> GetToolsAsync(CancellationToken ct)
    {
        await Task.Delay(250, ct); // simulated lookup, so the loading state is real
        var today = clock.Today;
        return [.. Catalog.Tools.Select(t =>
        {
            var left = t.DaysLeft(today);
            return new ToolStatus(t.Id, t.Name, t.Use, t.Calibrated, t.Due, left, Math.Clamp((double)left / t.SpanDays, 0, 1), t.IsDueSoon(today));
        })];
    }
}

/// <summary>The work order and its queue. Simulated: data comes from the catalogue.</summary>
public interface IWorkOrderService
{
    ValueTask<WorkOrder> GetWorkOrderAsync(CancellationToken ct);
}

public sealed record WorkOrder(string Number, string Title, string Due, string Standard, ImmutableList<QueueItem> DueToday, ImmutableList<QueueItem> Scheduled)
{
    public string Summary => $"Due {Due} · {Standard} · {DueToday.Count + Scheduled.Count} items";
}

public sealed class WorkOrderService : IWorkOrderService
{
    public async ValueTask<WorkOrder> GetWorkOrderAsync(CancellationToken ct)
    {
        await Task.Delay(200, ct);
        return new WorkOrder(Catalog.WorkOrder, "Hall B rigging, 12-month check", "Dec 09", "ASME B30.26",
            [.. Catalog.Queue.Where(q => !q.IsScheduled)], [.. Catalog.Queue.Where(q => q.IsScheduled)]);
    }
}
