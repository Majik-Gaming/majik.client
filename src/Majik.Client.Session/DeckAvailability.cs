namespace Majik.Client.Session;

/// <summary>
/// What the engine says is left of a built-in deck once the cards a game refuses are taken out
/// (engine #4886; owner decision #4884: a card is refused until every printed line is proved in a
/// real game). The deck list does not change; a deck the engine marks not available is listed as
/// such and never starts a game. Every value is the engine's (<c>BotDeckAvailability</c>): the
/// client counts nothing and decides no legality.
/// </summary>
/// <param name="Deck">A name from <see cref="BuiltInDecks.Names"/>.</param>
/// <param name="MainDeckCards">The copies in the main deck.</param>
/// <param name="PlayableCards">The copies a game does not refuse.</param>
/// <param name="IsAvailable">The engine's answer: enough of the main deck is playable (CR 100.2a).</param>
/// <param name="Refused">The main-deck cards a game refuses, by name.</param>
public sealed record DeckAvailability(
    string Deck,
    int MainDeckCards,
    int PlayableCards,
    bool IsAvailable,
    IReadOnlyList<RefusedDeckCard> Refused)
{
    /// <summary>Why the deck can't be played in the chosen format (#183); null for a legal deck.</summary>
    public IllegalInFormat? Illegal { get; init; }

    /// <summary>A deck with nothing refused (scripted screens and tests).</summary>
    public static DeckAvailability Whole(string deck, int cards = 60) => new(deck, cards, cards, true, []);

    /// <summary>A deck with only <paramref name="playable"/> of its cards playable (scripted screens and tests).</summary>
    public static DeckAvailability Short(string deck, int playable, int cards = 60, params RefusedDeckCard[] refused) =>
        new(deck, cards, playable, false, refused);
}

/// <summary>A deck the engine's deck check refuses in a format (#183).</summary>
/// <param name="Format">The format's name ("Legacy").</param>
/// <param name="Problems">Every reason, in the engine's words; never empty.</param>
public sealed record IllegalInFormat(string Format, IReadOnlyList<string> Problems)
{
    private readonly string? _headline;

    /// <summary>The short line that says the deck can't be played: "Not legal in Legacy", unless a
    /// saved deck is refused for something else ("3 cards can't be played yet").</summary>
    public string Headline
    {
        get => _headline ?? $"Not legal in {Format}";
        init => _headline = value;
    }

    /// <summary>Null when there is no problem.</summary>
    public static IllegalInFormat? Of(MatchFormat format, IReadOnlyList<string> problems)
    {
        ArgumentNullException.ThrowIfNull(format);
        ArgumentNullException.ThrowIfNull(problems);
        return problems.Count == 0 ? null : new IllegalInFormat(format.Name, problems);
    }
}

/// <summary>A main-deck card a game refuses.</summary>
/// <param name="Name">The card as the list names it.</param>
/// <param name="Copies">Its copies in the main deck.</param>
/// <param name="Reason">The engine's full reason.</param>
/// <param name="NotProved">True when the card has a definition and is refused only because a
/// printed line is not proved in a real game.</param>
public sealed record RefusedDeckCard(string Name, int Copies, string Reason, bool NotProved);
