using Majik.Client.Session;
using Majik.Client.Session.Decks;

namespace Majik.Client.Ui.Decks;

/// <summary>What the deck builder asks the engine, none of it on the caller's thread. The gallery
/// and the tests answer by script.</summary>
public interface IBuilderEngine
{
    /// <summary>The index over the card pool.</summary>
    Task<CardBrowser> Cards { get; }

    /// <summary>The cards a game of that many seats takes, as far as known; null before the first
    /// answer.</summary>
    PlayableCards? Playable(int seats);

    /// <summary>Check the cards again after a check that stopped.</summary>
    void Retry(int seats);

    /// <summary>The cards a deck with this commander or pair (none: not chosen yet) may not hold,
    /// each with the engine's reason.</summary>
    Task<IReadOnlyDictionary<string, string>> NotAllowedWith(IReadOnlyList<string> commanders);

    /// <summary>The cards the engine takes as a second commander beside this one.</summary>
    Task<IReadOnlySet<string>> PartnersOf(string commander, CancellationToken cancel);

    /// <summary>The cards the engine takes as a companion.</summary>
    Task<IReadOnlySet<string>> Companions(CancellationToken cancel);

    /// <summary>Ask why these cards do not work, those on screen; never waits.</summary>
    void AskReasons(IReadOnlyList<string> names, int seats);

    /// <summary>Whether the engine has answered for the card; <paramref name="why"/> is its own
    /// words, null for a card that works.</summary>
    bool TryReason(string name, int seats, out string? why);

    /// <summary>Check this deck; <see cref="Answer"/> says it when done.</summary>
    void Ask(SavedDeck deck, int seats);

    /// <summary>The last check's answer, for that deck or an earlier one.</summary>
    DeckAnswer? Answer { get; }

    bool Checking { get; }
}

/// <summary>The engine's answers for the builder (<see cref="PoolAnswers"/>,
/// <see cref="DeckVerdict"/>).</summary>
public sealed class BuilderEngine : IBuilderEngine
{
    private readonly DeckVerdict _verdict = new();

    public Task<CardBrowser> Cards => CardBrowser.Shared;

    public PlayableCards? Playable(int seats) => PoolAnswers.Shared.Playable(seats);

    public void Retry(int seats) => _ = PoolAnswers.Shared.Confirmation(seats);

    public Task<IReadOnlyDictionary<string, string>> NotAllowedWith(IReadOnlyList<string> commanders) =>
        PoolAnswers.Shared.NotAllowedWith(commanders);

    public Task<IReadOnlySet<string>> PartnersOf(string commander, CancellationToken cancel) =>
        PoolAnswers.Shared.PartnersOf(commander, cancel);

    public Task<IReadOnlySet<string>> Companions(CancellationToken cancel) => PoolAnswers.Shared.Companions(cancel);

    public void AskReasons(IReadOnlyList<string> names, int seats) => CardReasons.Shared.Ask(names, seats);

    public bool TryReason(string name, int seats, out string? why) => CardReasons.Shared.TryGet(name, seats, out why);

    public void Ask(SavedDeck deck, int seats) => _verdict.Ask(deck, MatchFormat.Commander, seats);

    public DeckAnswer? Answer => _verdict.Latest;

    public bool Checking => _verdict.Checking;
}
