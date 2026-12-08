using Microsoft.UI.Xaml.Input;
using Proof.Domain;
using Windows.System;

namespace Proof.Presentation;

public sealed partial class PaletteDialog : Proof.Controls.ShellDialog
{
    public PaletteDialog()
    {
        this.InitializeComponent();
        Opened += (_, _) => QueryBox.Focus(FocusState.Programmatic);
    }

    // xaml-lint: allow codebehind - keyboard routing from the filter field to the list has no XAML surface:
    // focus stays in the TextBox while ↑/↓ move the list selection and Enter runs it (prototype palKey).
    private void OnQueryKeyDown(object sender, KeyRoutedEventArgs e)
    {
        var count = CommandList.Items.Count;
        switch (e.Key)
        {
            case VirtualKey.Down when count > 0:
                CommandList.SelectedIndex = Math.Min(count - 1, CommandList.SelectedIndex + 1);
                CommandList.ScrollIntoView(CommandList.SelectedItem);
                e.Handled = true;
                break;
            case VirtualKey.Up when count > 0:
                CommandList.SelectedIndex = Math.Max(0, CommandList.SelectedIndex - 1);
                CommandList.ScrollIntoView(CommandList.SelectedItem);
                e.Handled = true;
                break;
            case VirtualKey.Enter when count > 0:
                var command = (CommandList.SelectedItem ?? CommandList.Items[0]) as PaletteCommand;
                if (command is not null && DataContext is PaletteViewModel vm)
                {
                    vm.Run.Execute(command);
                }
                e.Handled = true;
                break;
        }
    }
}
