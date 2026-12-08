namespace Proof.Controls;

/// <summary>
/// Base for the shell's dialogs. IThemeService themes the window content, but a ContentDialog opens in its own popup
/// tree that follows Application.RequestedTheme instead, so a light app got a dark palette. Each open copies the
/// window content's ActualTheme onto the dialog.
/// </summary>
public partial class ShellDialog : ContentDialog
{
    public ShellDialog()
    {
        Loading += (_, _) =>
        {
            if (XamlRoot?.Content is FrameworkElement root)
            {
                RequestedTheme = root.ActualTheme;
            }
        };
    }
}
