using System.Runtime.CompilerServices;
using System.Threading.Channels;
using Proof.Domain;
using Proof.Services;
using Uno.Extensions.Toolkit;

namespace Proof.Presentation;

/// <summary>
/// Shell model (SPEC Architecture Brief → Models): pane toggles, theme, the palette, the shortcut sheet, and the queue
/// and inspector panes, which read the workbench store. It is the single runner of commands: the rail, the header,
/// the keyboard, the inspector's action bar and the palette all end here, and every workflow change goes to the store.
/// </summary>
public partial record MainModel(
    INavigator Navigator, IRouteNotifier Routes, IThemeService Theme, IWorkbench Bench, IMotion Motion,
    IWorkOrderService WorkOrders, IToolCalibrationService Calibration)
{
    public const string Inspect = "Inspect", Records = "Records", Tools = "Tools";

    // The section the route notifier last reported. Commands read it here: awaiting the AsyncEnumerable feed
    // would restart the stream and always return its first value (mvux gotcha G30).
    private readonly SectionBox _section = new();

    public IState<bool> QueueOpen => State.Value(this, () => true);

    public IState<bool> InspectorOpen => State.Value(this, () => true);

    public IState<bool> IsDark => State.Value(this, () => Theme.IsDark);

    public IFeed<WorkOrder> WorkOrder => Feed.Async(WorkOrders.GetWorkOrderAsync);

    /// <summary>The content region's destination, read from route changes (Inspect, Records or Tools).</summary>
    public IFeed<string> Section => Feed.AsyncEnumerable(SectionChanges);

    /// <summary>Reduced motion: starts from the platform setting, switched from the palette.</summary>
    public IFeed<bool> ReducedMotion => Feed.AsyncEnumerable(Motion.Watch);

    /// <summary>Everything the queue pane, inspector pane, breadcrumb and toasts show.</summary>
    public IFeed<ShellView> Shell => Feed.Combine(Feed.AsyncEnumerable(Bench.Watch), Section)
        .Select(x => WorkbenchView.Shell(x.Item1, x.Item2));

    /// <summary>Rail Tools cell: tooltip status and the caution badge, from the calibration windows.</summary>
    public IFeed<RailStatus> Rail => Feed.Async(async ct =>
    {
        var tools = await Calibration.GetToolsAsync(ct);
        var due = tools.Where(t => t.DueSoon).OrderBy(t => t.DaysLeft).FirstOrDefault();
        return due is null
            ? new RailStatus("Tool calibration", false, "Tools", "")
            : new RailStatus($"Tools · {due.Id} due in {due.DaysLeft} days", true, $"Tools, {due.Id} due in {due.DaysLeft} days",
                $"{due.Id} calibration due {due.Due:MMM dd}");
    });

    private async IAsyncEnumerable<string> SectionChanges([EnumeratorCancellation] CancellationToken ct)
    {
        var channel = Channel.CreateUnbounded<string>();
        var last = Inspect;
        void OnRoute(object? sender, RouteChangedEventArgs e)
        {
            // Nested routes arrive in the path segments (Main/Records); bare Main events carry no section.
            var segments = $"{e.Route?.Base}/{e.Route?.Path}".Split('/', StringSplitOptions.RemoveEmptyEntries);
            var section = segments.FirstOrDefault(x => x is Inspect or Records or Tools);
            if (section is null || section == last) return;
            last = section;
            _section.Value = section;
            if (section != Inspect) Bench.Update(WorkbenchRules.LeaveInspect);
            channel.Writer.TryWrite(section);
        }
        Routes.RouteChanged += OnRoute;
        try
        {
            yield return Inspect;
            await foreach (var s in channel.Reader.ReadAllAsync(ct)) yield return s;
        }
        finally
        {
            Routes.RouteChanged -= OnRoute;
        }
    }

    private ValueTask Go(string section, CancellationToken ct) =>
        new(Navigator.NavigateRouteAsync(this, section, qualifier: Qualifiers.Nested, cancellation: ct));

    // ---------- shell ----------

    public async ValueTask ToggleQueue(CancellationToken ct) => await QueueOpen.UpdateAsync(open => !open, ct);

    public async ValueTask ToggleInspector(CancellationToken ct) => await InspectorOpen.UpdateAsync(open => !open, ct);

    public async ValueTask ToggleTheme(CancellationToken ct)
    {
        var dark = !Theme.IsDark;
        await Theme.SetThemeAsync(dark ? AppTheme.Dark : AppTheme.Light);
        await IsDark.SetAsync(dark, ct);
    }

    public async ValueTask ShowKeys(CancellationToken ct) =>
        await Navigator.NavigateViewAsync<KeysDialog>(this, qualifier: Qualifiers.Dialog, cancellation: ct);

    public async ValueTask GoTools(CancellationToken ct) => await Go(Tools, ct);

    /// <summary>Clears every inspection and the audit trail, and returns to the empty state with both panes open.</summary>
    public async ValueTask Reset(CancellationToken ct)
    {
        Bench.Reset();
        await QueueOpen.SetAsync(true, ct);
        await InspectorOpen.SetAsync(true, ct);
        await Go(Inspect, ct);
    }

    public async ValueTask OpenPalette(CancellationToken ct)
    {
        var commands = Palette.Commands(Bench.State, await QueueOpen, await InspectorOpen, Theme.IsDark, Motion.Reduced);
        var response = await Navigator.NavigateDataForResultAsync<PaletteRequest, PaletteCommand>(this, new PaletteRequest(commands), qualifier: Qualifiers.Dialog, cancellation: ct);
        var picked = response is null ? null : (await response.Result).SomeOrDefault();
        if (picked is not null)
        {
            await Run(picked.Id, ct);
        }
    }

    private async ValueTask Run(string id, CancellationToken ct)
    {
        switch (id)
        {
            case Palette.GoInspect: await Go(Inspect, ct); break;
            case Palette.GoRecords: await Go(Records, ct); break;
            case Palette.GoTools: await Go(Tools, ct); break;
            case Palette.ToggleQueue: await ToggleQueue(ct); break;
            case Palette.ToggleInspector: await ToggleInspector(ct); break;
            case Palette.ToggleTheme: await ToggleTheme(ct); break;
            case Palette.ToggleMotion: Motion.SetReduced(!Motion.Reduced); break;
            case Palette.ShowKeys: await ShowKeys(ct); break;
            case Palette.Reset: await Reset(ct); break;
            case Palette.ToggleLoupe: Bench.Update(WorkbenchRules.ToggleLoupe); break;
            case Palette.Capture: await Bench.CaptureAsync(); break;
            case Palette.RunTest: await Bench.RunTestAsync(false); break;
            case var o when o.StartsWith(Palette.OpenPrefix, StringComparison.Ordinal): await OpenPart(int.Parse(o[Palette.OpenPrefix.Length..]), ct); break;
            case var pt when pt.StartsWith(Palette.PointPrefix, StringComparison.Ordinal): Bench.Update(s => WorkbenchRules.PickPoint(s, int.Parse(pt[Palette.PointPrefix.Length..]))); break;
            case var m when m.StartsWith(Palette.ModePrefix, StringComparison.Ordinal): Bench.Update(s => WorkbenchRules.SetMode(s, Enum.Parse<ViewMode>(m[Palette.ModePrefix.Length..]))); break;
        }
    }

    // ---------- workbench ----------

    /// <summary>Opens a part from the queue (or the empty state) on the Inspect stage.</summary>
    public async ValueTask OpenPart(int part, CancellationToken ct)
    {
        Bench.Update(s => WorkbenchRules.OpenPart(s, part));
        await Go(Inspect, ct);
    }

    /// <summary>The inspector's action bar. Each action maps onto one store call.</summary>
    public async ValueTask Act(ActionId action, CancellationToken ct)
    {
        var now = DateTimeOffset.Now;
        switch (action)
        {
            case ActionId.Scan: await Bench.ScanAsync(); break;
            case ActionId.Begin: Bench.Update(s => WorkbenchRules.Advance(s, 2)); break;
            case ActionId.Capture: await Bench.CaptureAsync(); break;
            case ActionId.Next: Bench.Update(s => WorkbenchRules.StepPoint(s, 1)); break;
            case ActionId.Pass: Bench.Update(s => WorkbenchRules.Decide(s, Verdict.Pass, now)); break;
            case ActionId.Fail: Bench.Update(s => WorkbenchRules.Decide(s, Verdict.Fail, now)); break;
            case ActionId.Flag: Bench.Update(s => WorkbenchRules.Decide(s, Verdict.Flag, now)); break;
            case ActionId.ToLoadCheck: Bench.Update(s => WorkbenchRules.Advance(s, 3)); break;
            case ActionId.RecordHold or ActionId.ToRelease: Bench.Update(s => WorkbenchRules.Advance(s, 4)); break;
            case ActionId.RunTest or ActionId.Simulate or ActionId.Rerun: await Bench.RunTestAsync(false); break;
            case ActionId.IfRetorqued: await Bench.RunTestAsync(true); break;
            case ActionId.ShowAsFound: Bench.Update(WorkbenchRules.ShowAsFound); break;
            case ActionId.Rework: Bench.Update(s => WorkbenchRules.Rework(s, now)); break;
            case ActionId.NextPart:
                Bench.Update(WorkbenchRules.NextPart);
                if (Bench.State.Active is null) await QueueOpen.SetAsync(true, ct);
                break;
            case ActionId.Sign: break; // press-and-hold only: HoldStart / HoldEnd
        }
    }

    public ValueTask HoldStart() { Bench.HoldStart(); return ValueTask.CompletedTask; }

    public ValueTask HoldEnd() { Bench.HoldEnd(); return ValueTask.CompletedTask; }

    public ValueTask Undo() { Bench.Update(s => WorkbenchRules.Undo(s, DateTimeOffset.Now)); return ValueTask.CompletedTask; }

    public async ValueTask Retry() => await Bench.CaptureAsync();

    public ValueTask ToggleProcedure() { Bench.Update(WorkbenchRules.ToggleProcedure); return ValueTask.CompletedTask; }

    public ValueTask ToggleHistory() { Bench.Update(WorkbenchRules.ToggleHistory); return ValueTask.CompletedTask; }

    /// <summary>Opening the manual slider starts it at the load on screen.</summary>
    public async ValueTask ToggleManualLoad(CancellationToken ct)
    {
        await ManualLoad.SetAsync(Bench.State.Load, ct);
        Bench.Update(WorkbenchRules.ToggleManualLoad);
    }

    /// <summary>The manual load slider. Moving it stops a running ramp and shows the field at that load.</summary>
    public IState<double> ManualLoad => State.Value(this, () => 0d).ForEach(ApplyLoad);

    private ValueTask ApplyLoad(double load, CancellationToken ct)
    {
        if (Bench.State.ShowManualLoad && Math.Abs(Bench.State.Load - load) >= 0.5) Bench.Update(s => WorkbenchRules.SetLoad(s, load));
        return ValueTask.CompletedTask;
    }

    /// <summary>
    /// Global shortcuts (SPEC Interaction Brief → Keyboard), as canonical tokens from the page's key handler:
    /// "palette", "?", "[", "]", "1".."8", "next", "prev", "p", "f", "g", "v", "l", "enter".
    /// </summary>
    public async ValueTask Key(string key, CancellationToken ct)
    {
        switch (key)
        {
            case "palette": await OpenPalette(ct); return;
            case "?": await ShowKeys(ct); return;
            case "[": await ToggleQueue(ct); return;
            case "]": await ToggleInspector(ct); return;
        }
        var s = Bench.State;
        if (s.Current is not { } p || _section.Value != Inspect) return;
        var now = DateTimeOffset.Now;
        switch (key)
        {
            case "v": Bench.Update(WorkbenchRules.CycleMode); break;
            case "l": Bench.Update(WorkbenchRules.ToggleLoupe); break;
            case [>= '1' and <= '8']: Bench.Update(x => WorkbenchRules.PickPoint(x, key[0] - '1')); break;
            case "next" when p.Step == 2: Bench.Update(x => WorkbenchRules.StepPoint(x, 1)); break;
            case "prev" when p.Step == 2: Bench.Update(x => WorkbenchRules.StepPoint(x, -1)); break;
            case "p" or "f" or "g" when p.Step == 2 && p.Reads[p.Selected] is not null:
                var v = key == "p" ? Verdict.Pass : key == "f" ? Verdict.Fail : Verdict.Flag;
                Bench.Update(x => WorkbenchRules.Decide(x, v, now));
                break;
            case "enter" when WorkbenchView.Inspector(s).Primary is ActionId primary: await Act(primary, ct); break;
        }
    }
}

internal sealed class SectionBox
{
    public string Value { get; set; } = MainModel.Inspect;
}

public sealed record RailStatus(string ToolsTip, bool ToolsDue, string ToolsName, string DueTitle);
