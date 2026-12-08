namespace Proof.Models;

public record AppConfig
{
    public string? Environment { get; init; }
}

/// <summary>Simulated tool behaviour (SPEC: Errors and logging). FailEvery = N makes 1 in N captures fail, so the Retry path can be shown; 0 never fails.</summary>
public record MeasurementConfig
{
    public int FailEvery { get; init; }
}

/// <summary>Record storage. FailLoads = N makes the first N loads fail, so the Records error state and its Retry can be shown; 0 never fails.</summary>
public record RecordsConfig
{
    public int FailLoads { get; init; }
}
