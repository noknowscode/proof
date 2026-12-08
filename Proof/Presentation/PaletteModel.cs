using Proof.Domain;

namespace Proof.Presentation;

/// <summary>Commands the palette offers. MainModel builds it from shell state and runs the one that comes back.</summary>
public sealed record PaletteRequest(ImmutableList<PaletteCommand> Commands);

/// <summary>What the palette list shows for the current query.</summary>
public sealed record PaletteResults(ImmutableList<PaletteCommand> Items)
{
    public bool IsEmpty => Items.IsEmpty;
}

/// <summary>Command palette (SPEC route <c>!Palette</c>): filter as you type, return the chosen command to the caller.</summary>
public partial record PaletteModel(PaletteRequest Request, INavigator Navigator)
{
    public IState<string> Query => State.Value(this, () => string.Empty);

    public IFeed<PaletteResults> Results => Query.Select(q => new PaletteResults(Palette.Filter(Request.Commands, q)));

    public async ValueTask Run(PaletteCommand command, CancellationToken ct) =>
        await Navigator.NavigateBackWithResultAsync(this, data: command, cancellation: ct);
}
