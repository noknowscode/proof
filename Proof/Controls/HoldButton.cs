using System.Windows.Input;
using Microsoft.UI.Xaml.Input;
using Windows.System;

namespace Proof.Controls;

/// <summary>
/// Press-and-hold to sign (SPEC Interaction Brief). A Button has one Command for a completed click; signing needs the
/// press and the release, so this raises <see cref="PressCommand"/> on pointer or Space/Enter down and
/// <see cref="ReleaseCommand"/> on release, cancel or lost capture. The model owns the timer and decides what counts.
/// </summary>
public partial class HoldButton : Button
{
    private bool _down;

    public HoldButton() => DefaultStyleKey = typeof(Button);

    public ICommand? PressCommand { get => (ICommand?)GetValue(PressCommandProperty); set => SetValue(PressCommandProperty, value); }
    public static DependencyProperty PressCommandProperty { get; } =
        DependencyProperty.Register(nameof(PressCommand), typeof(ICommand), typeof(HoldButton), new PropertyMetadata(null));

    public ICommand? ReleaseCommand { get => (ICommand?)GetValue(ReleaseCommandProperty); set => SetValue(ReleaseCommandProperty, value); }
    public static DependencyProperty ReleaseCommandProperty { get; } =
        DependencyProperty.Register(nameof(ReleaseCommand), typeof(ICommand), typeof(HoldButton), new PropertyMetadata(null));

    private void Press()
    {
        if (_down || !IsEnabled) return;
        _down = true;
        if (PressCommand?.CanExecute(null) == true) PressCommand.Execute(null);
    }

    private void Release()
    {
        if (!_down) return;
        _down = false;
        if (ReleaseCommand?.CanExecute(null) == true) ReleaseCommand.Execute(null);
    }

    protected override void OnPointerPressed(PointerRoutedEventArgs e)
    {
        base.OnPointerPressed(e);
        CapturePointer(e.Pointer);
        Press();
    }

    protected override void OnPointerReleased(PointerRoutedEventArgs e) { base.OnPointerReleased(e); Release(); }
    protected override void OnPointerCanceled(PointerRoutedEventArgs e) { base.OnPointerCanceled(e); Release(); }
    protected override void OnPointerCaptureLost(PointerRoutedEventArgs e) { base.OnPointerCaptureLost(e); Release(); }

    protected override void OnKeyDown(KeyRoutedEventArgs e)
    {
        if (e.Key is VirtualKey.Space or VirtualKey.Enter) { Press(); e.Handled = true; return; }
        base.OnKeyDown(e);
    }

    protected override void OnKeyUp(KeyRoutedEventArgs e)
    {
        if (e.Key is VirtualKey.Space or VirtualKey.Enter) { Release(); e.Handled = true; return; }
        base.OnKeyUp(e);
    }

    protected override void OnLostFocus(RoutedEventArgs e) { base.OnLostFocus(e); Release(); }
}
