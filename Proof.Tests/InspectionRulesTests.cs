using Proof.Domain;

namespace Proof.Tests;

/// <summary>Rules ported from the Workbench prototype; numbers come from running the prototype's own code.</summary>
public class InspectionRulesTests
{
    private static Inspection Scanned(int part = 0) =>
        InspectionRules.Advance(InspectionRules.Scan(InspectionRules.Fresh(), Catalog.Parts[part].Measured[Catalog.IdMarkPoint]), 2);

    /// <summary>Captures and decides every open point with its suggested verdict (pass in band, fail out of band).</summary>
    private static Inspection RecordAll(Inspection i, int part = 0, bool passAll = false)
    {
        while (i.OpenCount > 0)
        {
            var p = i.Selected; var reading = Catalog.Parts[part].Measured[p];
            i = InspectionRules.Capture(i, p, reading);
            i = InspectionRules.Decide(i, passAll || Catalog.Points[p].InTolerance(reading) ? Verdict.Pass : Verdict.Fail);
        }
        return i;
    }

    [Test]
    public void Fresh_part_starts_at_identify_and_not_started()
    {
        var i = InspectionRules.Fresh();
        i.Step.Should().Be(1);
        InspectionRules.StageLabel(i).Should().Be("NOT STARTED");
    }

    [Test]
    public void Scan_records_the_id_mark_and_unlocks_inspect()
    {
        var i = InspectionRules.Scan(InspectionRules.Fresh(), 3.6);
        i.Status[Catalog.IdMarkPoint].Should().Be(PointStatus.Pass);
        i.MaxStep.Should().Be(2);
        InspectionRules.StageLabel(i).Should().Be("INSPECTING 1/8");
    }

    [Test]
    public void Decide_moves_to_the_next_open_point_and_wraps()
    {
        var i = Scanned();
        i.Selected.Should().Be(0);
        i = InspectionRules.Decide(InspectionRules.Capture(i, 0, 12.4), Verdict.Pass);
        i.Selected.Should().Be(1);
    }

    [Test]
    public void Decide_without_a_reading_is_ignored()
    {
        var i = Scanned();
        InspectionRules.Decide(i, Verdict.Pass).Should().Be(i);
    }

    [Test]
    public void A_failed_point_skips_the_proof_test_and_opens_release()
    {
        var i = RecordAll(Scanned(0));
        i.Status[2].Should().Be(PointStatus.Fail, "Bolt C reads 10.90 against 12.00 ± 0.80");
        i.MaxStep.Should().Be(4);
        i.Proof.Should().BeNull();
        InspectionRules.DecisionFor(i).Should().Be(Decision.Hold);
        InspectionRules.StageLabel(i).Should().Be("HOLD · TO SIGN");
        InspectionRules.SignLabel(InspectionRules.DecisionFor(i)).Should().Be("Sign out of service");
    }

    [Test]
    public void A_clean_part_must_pass_the_proof_test_before_release()
    {
        var i = RecordAll(Scanned(1), 1, passAll: true);
        i.HasFailure.Should().BeFalse();
        i.MaxStep.Should().Be(3);
        InspectionRules.StageLabel(i).Should().Be("LOAD CHECK");

        var sf = StressModel.Evaluate(i.Status).SafetyFactor;
        i = InspectionRules.ApplyProof(i, sf, whatIf: false);
        i.Proof.Should().Be(ProofResult.Held);
        i.MaxStep.Should().Be(4);
        InspectionRules.StageLabel(i).Should().Be("READY TO SIGN");
        InspectionRules.DecisionFor(i).Should().Be(Decision.Clear);
    }

    [Test]
    public void Second_anchor_fails_on_lockwire_slack()
    {
        var i = RecordAll(Scanned(1), 1);
        i.Status[4].Should().Be(PointStatus.Fail, "lockwire reads 4.30 against 3.00 ± 1.00");
        i.FailCount.Should().Be(1);
    }

    [Test]
    public void A_what_if_run_is_shown_but_never_recorded()
    {
        var i = RecordAll(Scanned(0));
        i = InspectionRules.ApplyProof(i, 1.73, whatIf: true);
        i.WhatIf.Should().BeTrue();
        i.Proof.Should().BeNull();
        i.SafetyFactor.Should().BeNull();
    }

    [Test]
    public void Changing_a_verdict_invalidates_the_proof_result()
    {
        var i = RecordAll(Scanned(1), 1, passAll: true);
        i = InspectionRules.ApplyProof(i, 1.73, false);
        i = InspectionRules.Decide(InspectionRules.Select(i, 0), Verdict.Flag);
        i.Proof.Should().BeNull();
        InspectionRules.DecisionFor(i).Should().Be(Decision.Refer);
    }

    [Test]
    public void Rework_reopens_failed_points_only()
    {
        var i = InspectionRules.Rework(RecordAll(Scanned(0)));
        i.Step.Should().Be(2);
        i.MaxStep.Should().Be(2);
        i.Status[2].Should().Be(PointStatus.Open);
        i.Reads[2].Should().BeNull();
        i.Reworked.Should().BeEquivalentTo([2]);
        i.Selected.Should().Be(2);
        i.OpenCount.Should().Be(1);
        Catalog.Points[2].InTolerance(Catalog.ReworkedReading(2)).Should().BeTrue();
    }

    [Test]
    public void Signing_locks_the_record()
    {
        var at = new DateTimeOffset(2026, 12, 8, 16, 55, 0, TimeSpan.Zero);
        var i = InspectionRules.Sign(RecordAll(Scanned(0)), at);
        InspectionRules.Sign(i, at.AddHours(1)).Signed.Should().Be(at);
        InspectionRules.StageLabel(i).Should().Be("HOLD");
    }

    [Test]
    public void GoStep_cannot_jump_past_the_unlocked_step()
    {
        var i = Scanned();
        InspectionRules.GoStep(i, 3).Should().Be(i);
    }
}

public class StressModelTests
{
    private static System.Collections.Immutable.ImmutableArray<PointStatus> All(PointStatus s) => [.. Enumerable.Repeat(s, 8)];

    [Test]
    public void Geometry_matches_the_prototype_edge_count() => AnchorGeometry.Shared.Count.Should().Be(3158);

    [Test]
    public void Loose_bolt_C_drops_the_margin_under_the_minimum()
    {
        var status = All(PointStatus.Pass).SetItem(2, PointStatus.Fail);
        var r = StressModel.Evaluate(status);
        r.SafetyFactor.Should().BeApproximately(1.4800, 0.0005);
        r.PeakName.Should().Be("BOLT C");
        r.SafetyFactor.Should().BeLessThan(Catalog.MinSafetyFactor);
    }

    [Test]
    public void Re_torqued_joint_clears_the_minimum()
    {
        var r = StressModel.Evaluate(All(PointStatus.Pass));
        r.SafetyFactor.Should().BeApproximately(1.7324, 0.0005);
        r.PeakName.Should().Be("EYE CROWN");
    }

    [Test]
    public void Two_loose_bolts_are_worse_than_one()
    {
        var two = All(PointStatus.Pass).SetItem(0, PointStatus.Fail).SetItem(1, PointStatus.Fail);
        StressModel.Evaluate(two).SafetyFactor.Should().BeApproximately(1.2770, 0.0005);
    }

    [Test]
    public void What_if_treats_failed_bolts_as_passed()
    {
        var i = new Inspection { Status = All(PointStatus.Pass).SetItem(2, PointStatus.Fail) };
        InspectionRules.EffectiveStatus(i, whatIf: true).Should().NotContain(PointStatus.Fail);
    }
}

public class ToolCalibrationTests
{
    [Test]
    public void MC25_is_due_soon_on_the_work_order_date()
    {
        var today = new DateOnly(2026, 12, 8);
        var mc = Catalog.Tools.Single(t => t.Id == "MC-25");
        mc.DaysLeft(today).Should().Be(10);
        mc.IsDueSoon(today).Should().BeTrue();
        Catalog.Tools.Count(t => t.IsDueSoon(today)).Should().Be(1);
    }
}
