using Proof.Domain;

namespace Proof.Presentation;

/// <summary>Commands the palette offers. MainModel builds it from shell state and runs the one that comes back.</summary>
public sealed record PaletteRequest(ImmutableList<PaletteCommand> Commands);

/// <summary>Command palette (SPEC route <c>!Palette</c>): filter as you type, return the chosen command to the caller.</summary>
public partial record PaletteModel(PaletteRequest Request, INavigator Navigator)
{
    public IState<string> Query => State.Value(this, () => string.Empty);

    // A list feed keeps its items as plain PaletteCommand records (a record feed would wrap them in bindable proxies).
    public IListFeed<PaletteCommand> Results => Query.Select(q => (IImmutableList<PaletteCommand>)Palette.Filter(Request.Commands, q)).AsListFeed();

    public IFeed<bool> NoMatch => Query.Select(q => Palette.Filter(Request.Commands, q).IsEmpty);

    public async ValueTask Run(PaletteCommand command, CancellationToken ct) =>
        await Navigator.NavigateBackWithResultAsync(this, data: command, cancellation: ct);
}
