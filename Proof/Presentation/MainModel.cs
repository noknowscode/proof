using Proof.Domain;
using Proof.Services;
using Uno.Extensions.Toolkit;

namespace Proof.Presentation;

/// <summary>
/// Shell model (SPEC Architecture Brief → Models): pane toggles, theme, the palette and the shortcut sheet.
/// It is the single runner of shell commands: the rail, the header, keyboard accelerators and the palette all end here.
/// </summary>
public partial record MainModel(INavigator Navigator, IThemeService Theme, IWorkOrderService WorkOrders, IToolCalibrationService Calibration)
{
    public IState<bool> QueueOpen => State.Value(this, () => true);

    public IState<bool> InspectorOpen => State.Value(this, () => true);

    public IState<bool> IsDark => State.Value(this, () => Theme.IsDark);

    public IFeed<WorkOrder> WorkOrder => Feed.Async(WorkOrders.GetWorkOrderAsync);

    /// <summary>Rail Tools cell: tooltip status and the caution badge, from the calibration windows.</summary>
    public IFeed<RailStatus> Rail => Feed.Async(async ct =>
    {
        var tools = await Calibration.GetToolsAsync(ct);
        var due = tools.Where(t => t.DueSoon).OrderBy(t => t.DaysLeft).FirstOrDefault();
        return due is null
            ? new RailStatus("Tool calibration", false, "Tools")
            : new RailStatus($"Tools · {due.Id} due in {due.DaysLeft} days", true, $"Tools, {due.Id} due in {due.DaysLeft} days");
    });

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

    public async ValueTask Reset(CancellationToken ct)
    {
        // Inspection progress resets here too once InspectModel exists (SPEC plan step 5).
        await QueueOpen.SetAsync(true, ct);
        await InspectorOpen.SetAsync(true, ct);
        await Navigator.NavigateRouteAsync(this, "Inspect", qualifier: Qualifiers.Nested, cancellation: ct);
    }

    public async ValueTask OpenPalette(CancellationToken ct)
    {
        var commands = Palette.ShellCommands(await QueueOpen, await InspectorOpen, Theme.IsDark);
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
            case Palette.GoInspect: await Navigator.NavigateRouteAsync(this, "Inspect", qualifier: Qualifiers.Nested, cancellation: ct); break;
            case Palette.GoRecords: await Navigator.NavigateRouteAsync(this, "Records", qualifier: Qualifiers.Nested, cancellation: ct); break;
            case Palette.GoTools: await Navigator.NavigateRouteAsync(this, "Tools", qualifier: Qualifiers.Nested, cancellation: ct); break;
            case Palette.ToggleQueue: await ToggleQueue(ct); break;
            case Palette.ToggleInspector: await ToggleInspector(ct); break;
            case Palette.ToggleTheme: await ToggleTheme(ct); break;
            case Palette.ShowKeys: await ShowKeys(ct); break;
            case Palette.Reset: await Reset(ct); break;
        }
    }
}

public sealed record RailStatus(string ToolsTip, bool ToolsDue, string ToolsName);
