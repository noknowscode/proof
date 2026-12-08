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
