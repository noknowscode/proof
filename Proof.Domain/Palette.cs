using System.Collections.Immutable;

namespace Proof.Domain;

/// <summary>One command palette entry. <see cref="Id"/> is what the shell runs; the rest is display.</summary>
public sealed record PaletteCommand(string Id, string Label, string Group, string Hint = "")
{
    public bool HasHint => Hint.Length > 0;
}

/// <summary>Palette rules ported from the prototype's <c>commands()</c>: which commands exist for the current shell state, and how typing filters them.</summary>
public static class Palette
{
    public const string GoInspect = "go:inspect", GoRecords = "go:records", GoTools = "go:tools";
    public const string ToggleQueue = "layout:queue", ToggleInspector = "layout:inspector";
    public const string ToggleTheme = "view:theme", ShowKeys = "help:keys", Reset = "help:reset";
    public const string ToggleMotion = "view:motion", ToggleLoupe = "view:loupe", Capture = "action:capture", RunTest = "action:test";
    public const string OpenPrefix = "queue:", PointPrefix = "point:", ModePrefix = "mode:";

    /// <summary>Every command for the workbench state, in the prototype's group order: Queue, Points, View, Action, then the shell's.</summary>
    public static ImmutableList<PaletteCommand> Commands(WorkbenchState s, bool queueOpen, bool inspectorOpen, bool dark, bool reducedMotion)
    {
        var list = ImmutableList.CreateBuilder<PaletteCommand>();
        foreach (var q in Catalog.Queue.Where(q => !q.IsScheduled))
            list.Add(new(OpenPrefix + q.Part, $"Open {q.Name} {q.Serial}", "Queue"));
        var p = s.Current;
        if (p is { Step: >= 2 })
            for (var i = 0; i < Catalog.Points.Count; i++)
                list.Add(new(PointPrefix + i, $"Go to point {WorkbenchView.Pad(i)} · {Catalog.Points[i].Title}", "Points", (i + 1).ToString()));
        if (p is not null)
        {
            list.Add(new(ModePrefix + ViewMode.Photo, "Lit view", "View", "V"));
            list.Add(new(ModePrefix + ViewMode.Raking, "Raking light view", "View", "V"));
            list.Add(new(ModePrefix + ViewMode.Wire, "Wireframe view", "View", "V"));
            list.Add(new(ModePrefix + ViewMode.Section, "Section view", "View", "V"));
            if (p.MaxStep >= 3) list.Add(new(ModePrefix + ViewMode.Stress, "Stress test view", "View", "V"));
            list.Add(new(ToggleLoupe, (s.Loupe ? "Hide" : "Show") + " X-ray loupe", "View", "L"));
            if (p.Step == 2 && p.Reads[p.Selected] is null) list.Add(new(Capture, "Capture reading", "Action", "↵"));
            if (p.Step == 3) list.Add(new(RunTest, "Run proof test", "Action"));
        }
        list.AddRange(ShellCommands(queueOpen, inspectorOpen, dark).Where(c => c.Id != GoInspect || p is null));
        list.Insert(list.FindIndex(c => c.Id == ShowKeys), new(ToggleMotion, reducedMotion ? "Turn reduced motion off" : "Reduce motion", "View"));
        return list.ToImmutable();
    }

    /// <summary>Shell-level commands, in the prototype's group order (Go to, Layout, View, Help).
    /// Inspection commands (Queue, Points, View modes, Action) join when the inspect screen exists.</summary>
    public static ImmutableList<PaletteCommand> ShellCommands(bool queueOpen, bool inspectorOpen, bool dark) =>
    [
        new(GoInspect, "Inspect", "Go to"),
        new(GoRecords, "Records & audit trail", "Go to"),
        new(GoTools, "Tool calibration", "Go to"),
        new(ToggleQueue, (queueOpen ? "Hide" : "Show") + " queue panel", "Layout", "["),
        new(ToggleInspector, (inspectorOpen ? "Hide" : "Show") + " inspector panel", "Layout", "]"),
        new(ToggleTheme, dark ? "Switch to light theme" : "Switch to dark theme", "View"),
        new(ShowKeys, "Keyboard shortcuts", "Help", "?"),
        new(Reset, "Reset demo", "Help"),
    ];

    /// <summary>Case-insensitive substring match over "label group", as the prototype does; a blank query keeps everything.</summary>
    public static ImmutableList<PaletteCommand> Filter(IEnumerable<PaletteCommand> commands, string? query)
    {
        var q = query?.Trim();
        return string.IsNullOrEmpty(q)
            ? [.. commands]
            : [.. commands.Where(c => (c.Label + " " + c.Group).Contains(q, StringComparison.OrdinalIgnoreCase))];
    }
}
