using Proof.Domain;

namespace Proof.Tests;

/// <summary>Workbench transitions and projections, walked the way the prototype's runtime flow walks them.</summary>
public class WorkbenchTests
{
    private static readonly DateTimeOffset At = new(2026, 12, 8, 14, 20, 0, TimeSpan.FromHours(-5));

    private static WorkbenchState Open(int part = 0) => WorkbenchRules.OpenPart(WorkbenchRules.Fresh(), part);

    private static WorkbenchState Scanned(int part = 0)
    {
        var s = WorkbenchRules.BeginScan(Open(part));
        s = WorkbenchRules.CompleteScan(s, part, At);
        return WorkbenchRules.Advance(s, 2);
    }

    /// <summary>Captures and decides every open point with the suggested verdict.</summary>
    private static WorkbenchState RecordAll(WorkbenchState s, bool passAll = false)
    {
        var part = s.Active!.Value;
        while (s.Current!.OpenCount > 0)
        {
            var i = s.Current.Selected;
            s = WorkbenchRules.CompleteCapture(WorkbenchRules.BeginCapture(s), part, i, At);
            var r = s.Current!.Reads[i]!.Value;
            s = WorkbenchRules.Decide(s, passAll || Catalog.Points[i].InTolerance(r) ? Verdict.Pass : Verdict.Fail, At);
        }
        return s;
    }

    [Test]
    public void Scan_records_the_id_mark_logs_and_toasts()
    {
        var s = WorkbenchRules.CompleteScan(WorkbenchRules.BeginScan(Open()), 0, At);
        s.Current!.Scanned.Should().BeTrue();
        s.Busy.Should().Be(Busy.None);
        s.Toast!.Text.Should().Be("Serial C4-00917 matches WO-4471");
        s.Events[0].Text.Should().Be("Scanned serial C4-00917 · grade 3.60");
        WorkbenchView.Inspector(s).Actions.Single().Id.Should().Be(ActionId.Begin);
    }

    [Test]
    public void Capture_for_a_point_no_longer_selected_is_dropped()
    {
        var s = WorkbenchRules.BeginCapture(Scanned());
        var asked = s.Current!.Selected;
        s = WorkbenchRules.PickPoint(s, (asked + 1) % 8);
        s.Busy.Should().Be(Busy.None);
        WorkbenchRules.CompleteCapture(s, 0, asked, At).Current!.Reads[asked].Should().BeNull();
    }

    [Test]
    public void Failed_bolt_C_skips_to_hold_and_load_check_stays_optional()
    {
        var s = RecordAll(Scanned());
        s.Current!.Status[2].Should().Be(PointStatus.Fail);
        s.Current.MaxStep.Should().Be(4);
        var v = WorkbenchView.Inspector(s);
        v.Actions.Single().Id.Should().Be(ActionId.RecordHold);
        v.Hint.Should().Be("A FAILED POINT HOLDS THE PART · PROOF TEST OPTIONAL");
        WorkbenchView.StageOf(s.Current).Stage.Should().Be("HOLD · TO SIGN");
    }

    [Test]
    public void Undo_restores_the_decision_before_it()
    {
        var s = Scanned();
        var i = s.Current!.Selected;
        s = WorkbenchRules.CompleteCapture(WorkbenchRules.BeginCapture(s), 0, i, At);
        var before = s.Current!;
        s = WorkbenchRules.Decide(s, Verdict.Fail, At);
        s.Toast!.CanUndo.Should().BeTrue();
        WorkbenchView.Shell(s, "Inspect").HasUndo.Should().BeTrue();
        s = WorkbenchRules.Undo(s, At);
        s.Current.Should().Be(before);
        s.Toast.Should().BeNull();
        s.Events[0].Text.Should().Be("Undid last decision");
    }

    [Test]
    public void Proof_test_on_the_held_part_reads_1_48_and_what_if_1_73()
    {
        var s = WorkbenchRules.Advance(RecordAll(Scanned()), 3);
        s.Mode.Should().Be(ViewMode.Stress);
        s = WorkbenchRules.CompleteTest(WorkbenchRules.BeginTest(s, whatIf: false), 0, At);
        s.Current!.SafetyFactor.Should().BeApproximately(1.48, 0.005);
        WorkbenchView.Inspector(s).LoadCheck!.Title.Should().Be("Held for Bolt C");
        s = WorkbenchRules.CompleteTest(WorkbenchRules.BeginTest(s, whatIf: true), 0, At);
        WorkbenchView.Inspector(s).LoadCheck!.Big.Should().Be("1.73");
        s.Current!.SafetyFactor.Should().BeApproximately(1.48, 0.005, "a what-if is shown, never recorded");
        WorkbenchView.Inspector(WorkbenchRules.ShowAsFound(s)).LoadCheck!.Tag.Should().Be("AS FOUND");
    }

    [Test]
    public void Rework_reopens_bolt_C_and_reads_near_nominal()
    {
        var s = WorkbenchRules.Advance(RecordAll(Scanned()), 4);
        s = WorkbenchRules.Rework(s, At);
        s.Current!.Step.Should().Be(2);
        s.Current.Selected.Should().Be(2);
        s.Toast!.Text.Should().Be("Rework issued · re-inspect Bolt C");
        s = WorkbenchRules.CompleteCapture(WorkbenchRules.BeginCapture(s), 0, 2, At);
        s.Current!.Reads[2].Should().Be(Catalog.ReworkedReading(2));
    }

    [Test]
    public void Clean_path_on_C5_signs_a_release()
    {
        var s = RecordAll(Scanned(1), passAll: true);
        s = WorkbenchRules.Advance(s, 3);
        s = WorkbenchRules.CompleteTest(WorkbenchRules.BeginTest(s, false), 1, At);
        s.Current!.Proof.Should().Be(ProofResult.Held);
        s = WorkbenchRules.Advance(s, 4);
        WorkbenchView.Inspector(s).Actions.Single().Label.Should().Be("Sign release");
        s = WorkbenchRules.Sign(s, At);
        s.Current!.IsSigned.Should().BeTrue();
        s.Toast!.Text.Should().Be("Released for service · record signed");
        var stage = WorkbenchView.Stage(s);
        stage.ShowStamp.Should().BeTrue();
        stage.StampWord.Should().Be("RELEASED");
        WorkbenchView.Inspector(s).Actions.Single().Label.Should().Be("Next anchor");
    }

    [Test]
    public void Next_part_after_both_signed_closes_the_stage()
    {
        var s = Open() with { Parts = [InspectionRules.Fresh() with { Signed = At }, InspectionRules.Fresh() with { Signed = At }] };
        WorkbenchRules.NextPart(s).Active.Should().BeNull();
        WorkbenchView.Empty(s, new DateOnly(2026, 12, 8)).Title.Should().Be("Today’s anchors are signed.");
    }

    [Test]
    public void Empty_state_counts_down_the_day()
    {
        var s = WorkbenchRules.Fresh();
        var e = WorkbenchView.Empty(s, new DateOnly(2026, 12, 8));
        e.Title.Should().Be("Two anchors due today.");
        e.Cta.Should().Be("Start C4-00917");
        e.Date.Should().Be("TUESDAY · DEC 08");
    }

    [Test]
    public void Stress_mode_needs_every_point_recorded()
    {
        var s = Scanned();
        WorkbenchRules.SetMode(s, ViewMode.Stress).Mode.Should().Be(ViewMode.Photo);
        // Lit → Raking → Wire → Section → Lit: the cycle skips Stress until the points are recorded.
        var seen = new List<ViewMode>();
        for (var i = 0; i < 4; i++) { s = WorkbenchRules.CycleMode(s); seen.Add(s.Mode); }
        seen.Should().Equal(ViewMode.Raking, ViewMode.Wire, ViewMode.Section, ViewMode.Photo);
    }

    [Test]
    public void Lamp_and_section_stay_in_range()
    {
        var s = WorkbenchRules.SetLamp(Scanned(), -30, 120);
        (s.LampAzimuth, s.LampElevation).Should().Be((330, 88));
        WorkbenchRules.SetSectionCut(s, 500).SectionCut.Should().Be(60);
    }

    [Test]
    public void Trace_needs_a_part_on_the_stage()
    {
        WorkbenchRules.ToggleTrace(new WorkbenchState()).Trace.Should().BeFalse();
        WorkbenchRules.ToggleTrace(Scanned()).Trace.Should().BeTrue();
    }

    [Test]
    public void Nice_name_keeps_the_bolt_letter_capital() =>
        WorkbenchView.NiceName("BOLT C").Should().Be("Bolt C");
}

public class CameraTests
{
    [Test]
    public void Home_pose_puts_the_model_origin_at_the_frame_centre()
    {
        var (x, y, _) = new Camera(Pose.Home).Project(0, 0, 0);
        x.Should().BeApproximately(Camera.Cx, 0.01f);
        y.Should().BeApproximately(Camera.Cy, 0.01f);
    }

    [Test]
    public void Pitch_stops_at_the_limit()
    {
        Pose.Home.Rotate(0, 10).Pitch.Should().Be(Pose.PitchLimit);
        Pose.Home.Rotate(0, -10).Pitch.Should().Be(-Pose.PitchLimit);
    }

    [Test]
    public void Bucket_reaches_past_yield_only_near_proof_load()
    {
        var f = StressModel.Evaluate([.. Enumerable.Repeat(PointStatus.Pass, 8)]);
        Camera.Bucket((float)f.Max, 0).Should().Be(0);
        Camera.Bucket((float)f.Max, Catalog.ProofLoadKn).Should().BeGreaterThan(5);
    }
}

public class RecordSnapshotTests
{
    private static readonly DateTimeOffset At = new(2026, 12, 8, 9, 30, 0, TimeSpan.Zero);

    private static WorkbenchState Worked()
    {
        var s = WorkbenchRules.OpenPart(WorkbenchRules.Fresh(), 0);
        s = WorkbenchRules.CompleteScan(WorkbenchRules.BeginScan(s), 0, At);
        return s;
    }

    [Test]
    public void Snapshot_round_trips_through_json()
    {
        var s = Worked();
        var json = System.Text.Json.JsonSerializer.Serialize(WorkbenchRules.Snapshot(s), RecordJson.Default.RecordSnapshot);
        var back = System.Text.Json.JsonSerializer.Deserialize(json, RecordJson.Default.RecordSnapshot)!;

        back.Parts.Should().HaveCount(2);
        back.Parts[0].Scanned.Should().BeTrue();
        back.Parts[0].Reads.Should().Equal(s.Parts[0].Reads);
        back.Parts[0].Status.Should().Equal(s.Parts[0].Status);
        back.Events.Select(e => (e.At, e.Who, e.Text)).Should().Equal(s.Events.Select(e => (e.At, e.Who, e.Text)));
        json.Should().NotContain("OpenCount", "computed members are not stored");
    }

    [Test]
    public void Restore_applies_to_an_untouched_state()
    {
        var stored = WorkbenchRules.Snapshot(Worked());
        var restored = WorkbenchRules.Restore(WorkbenchRules.Fresh(), stored);
        restored.Parts[0].Scanned.Should().BeTrue();
        restored.Events.Should().NotBeEmpty();
    }

    [Test]
    public void Restore_never_overwrites_work_started_since_launch()
    {
        var stored = WorkbenchRules.Snapshot(WorkbenchRules.Fresh());
        var live = Worked();
        WorkbenchRules.Restore(live, stored).Should().BeSameAs(live);
    }

    [Test]
    public void Only_parts_and_events_count_as_a_record_change()
    {
        var s = Worked();
        WorkbenchRules.RecordChanged(s, s with { Loupe = true, Save = SaveState.Saving }).Should().BeFalse();
        WorkbenchRules.RecordChanged(s, WorkbenchRules.Fresh()).Should().BeTrue();
    }

    [Test]
    public void Records_lists_only_parts_with_an_inspection_started()
    {
        WorkbenchView.Records(WorkbenchRules.Fresh()).Should().BeEmpty("absence is data: the page shows its empty state");
        var rows = WorkbenchView.Records(Worked());
        rows.Should().ContainSingle();
        rows[0].Serial.Should().Be(Catalog.Parts[0].Serial);
        rows[0].Points.Should().Be("1/8 POINTS");
        rows[0].Signed.Should().Be("NOT SIGNED");
    }
}

public class ScanProjectionTests
{
    [Test]
    public void Shell_and_stage_project_through_a_scan()
    {
        var at = DateTimeOffset.Now;
        var s = WorkbenchRules.OpenPart(WorkbenchRules.Fresh(), 0);
        s = WorkbenchRules.BeginScan(s);
        s.Busy.Should().Be(Busy.Scanning);
        _ = WorkbenchView.Shell(s, "Inspect");
        _ = WorkbenchView.Stage(s);
        s = WorkbenchRules.CompleteScan(s, 0, at);
        _ = WorkbenchView.Shell(s, "Inspect");
        _ = WorkbenchView.Stage(s);
        _ = WorkbenchView.Records(s);
        s.Parts[0].Scanned.Should().BeTrue();
    }
}
