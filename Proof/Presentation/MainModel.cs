namespace Proof.Presentation;

/// <summary>Shell model. Pane toggles, palette, toasts and theme land here in the screen-building phase (SPEC Architecture Brief).</summary>
public partial record MainModel(IStringLocalizer Localizer)
{
    public string Title => Localizer["ApplicationName"];
}
