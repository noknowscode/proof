using Proof.Domain;
using ProofLab.Core.Mechanics;
using Lab = ProofLab.Core.Bench;

namespace Proof.Presentation;

/// <summary>
/// Turns the workbench state into the frame Proof Lab's renderer draws. Proof stays the single writer: the stage
/// only reads. The stress view shows Proof Lab's frame model solved for the load on screen and the cap-screw readings.
/// </summary>
public static class LabScene
{
    /// <summary>Proof records cap-screw torque in tens of newton-metres (12.0 nominal); the frame model works in N·m (120 nominal).</summary>
    private const double TorqueScale = Rig.NominalTorque / 12.0;

    private static (double Load, double A, double B, double C, double D, LoadReport Report)? _solved;

    public static Lab.SceneFrame From(WorkbenchState s, bool reducedMotion)
    {
        var units = s.Parts.Select(p => Lab.UnitInspection.Fresh with
        {
            Stage = (Lab.Stage)Math.Clamp(p.Step, 1, 4),
            Identified = true,
            Torque = [.. Enumerable.Range(0, 4).Select(i => p.Reads[i] is double r ? r * TorqueScale : double.NaN)],
        }).ToImmutableArray();

        var mode = s.Mode switch
        {
            ViewMode.Raking => Lab.ViewMode.Raking, ViewMode.Wire => Lab.ViewMode.Wire,
            ViewMode.Stress => Lab.ViewMode.Stress, ViewMode.Section => Lab.ViewMode.Section, _ => Lab.ViewMode.Lit,
        };
        var lit = s.Mode is ViewMode.Photo or ViewMode.Raking;
        var tool = s.Loupe && lit ? Lab.Tool.Lens : s.Mode == ViewMode.Raking ? Lab.Tool.Lamp : Lab.Tool.Orbit;
        var active = s.Active ?? -1;
        var state = new Lab.BenchState(active, units, mode, tool, new Lab.Lamp(s.LampAzimuth, s.LampElevation, 1.0, 5200), 0.18, 20,
            s.SectionCut, s.Trace, ImmutableList<Lab.BenchState>.Empty, null, active, 0);

        LoadReport? report = null;
        if (s.Mode == ViewMode.Stress && state.Current is { } unit && s.Load > 0)
        {
            var load = unit.Case with { WorkingLoadKn = s.Load };
            var t = load.TorqueNm;
            if (_solved is not { } hit || hit.Load != s.Load || hit.A != t[0] || hit.B != t[1] || hit.C != t[2] || hit.D != t[3])
                _solved = hit = (s.Load, t[0], t[1], t[2], t[3], AnchorAnalysis.Shared.Run(load));
            report = hit.Report;
        }
        var settings = Lab.LabSettings.Default with { ReducedMotion = reducedMotion, PerfHud = false };
        return new Lab.SceneFrame(new Lab.BenchSnapshot(state, report, Lab.RenderStats.Starting, settings));
    }
}
