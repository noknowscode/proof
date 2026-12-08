namespace Proof.Presentation;

public sealed partial class KeysDialog : Proof.Controls.ShellDialog
{
    public KeysDialog() => this.InitializeComponent();
}

/// <summary>One row of the keyboard sheet.</summary>
public sealed record Shortcut(string Keys, string Action)
{
    public string Spoken => $"{Keys}: {Action}";
}

/// <summary>
/// The shortcuts that work today, in the prototype's order. The inspect-screen keys (1–8, ← →, ↵, P F G, V, L)
/// join when that screen lands (SPEC plan step 5), so the sheet never lists a key that does nothing.
/// </summary>
public static class Shortcuts
{
    public static IReadOnlyList<Shortcut> All { get; } =
    [
        new("Ctrl K", "Command palette"),
        new("[  ]", "Show or hide the queue and inspector"),
        new("?", "This sheet"),
    ];
}
