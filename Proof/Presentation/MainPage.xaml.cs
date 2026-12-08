using Microsoft.UI.Xaml.Input;
using Windows.System;
using Windows.UI.Core;

namespace Proof.Presentation;

public sealed partial class MainPage : Page
{
    public MainPage()
    {
        this.InitializeComponent();
    }

    // Global shortcuts: one handler maps raw keys to tokens and hands them to MainModel.Key, which decides what they do.
    // Replaces per-element KeyboardAccelerators, which the App MCP cannot drive and which spread the shortcut map across
    // the page. Keys already handled by a focused control (Enter on a button, typing in a text box) never reach here.
    // xaml-lint: allow codebehind - page-wide key routing has no XAML surface; the model owns every action
    private void OnKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.OriginalSource is TextBox || DataContext is not MainViewModel vm) return;
        var ctrl = Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Control).HasFlag(CoreVirtualKeyStates.Down);
        var shift = Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Shift).HasFlag(CoreVirtualKeyStates.Down);
        var token = (e.Key, ctrl, shift) switch
        {
            (VirtualKey.K, true, _) => "palette",
            ((VirtualKey)191, false, true) => "?",
            ((VirtualKey)219, false, _) => "[",
            ((VirtualKey)221, false, _) => "]",
            (>= VirtualKey.Number1 and <= VirtualKey.Number8, false, false) => ((char)('1' + (e.Key - VirtualKey.Number1))).ToString(),
            (>= VirtualKey.NumberPad1 and <= VirtualKey.NumberPad8, false, _) => ((char)('1' + (e.Key - VirtualKey.NumberPad1))).ToString(),
            (VirtualKey.Right or VirtualKey.Down, false, _) => "next",
            (VirtualKey.Left or VirtualKey.Up, false, _) => "prev",
            (VirtualKey.P, false, false) => "p",
            (VirtualKey.F, false, false) => "f",
            (VirtualKey.G, false, false) => "g",
            (VirtualKey.V, false, false) => "v",
            (VirtualKey.L, false, false) => "l",
            (VirtualKey.Enter, false, false) => "enter",
            _ => null,
        };
        if (token is null) return;
        e.Handled = true;
        vm.Key.Execute(token);
    }
}
