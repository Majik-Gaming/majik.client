using Majik.Client.Session;
using Majik.Client.Session.Decks;

namespace Majik.Client.Ui.Decks;

/// <summary>
/// How a saved deck is offered, from the check of it (<see cref="DeckImport"/>): playable, or
/// listed greyed with the reason. Nothing here judges a deck or a card.
/// </summary>
public static class SavedDeckOffer
{
    /// <summary>Said while the check has not answered yet.</summary>
    public const string Checking = "Checking the deck...";

    /// <summary>Said when the check itself failed: the deck starts no game.</summary>
    public const string NotChecked = "This deck could not be checked";

    /// <summary>The format a saved deck is checked in: its own when it, or the game, is played with
    /// a commander, else the game's (#183: a list may be legal in more than its own).</summary>
    public static MatchFormat CheckFormat(SavedDeck deck, MatchFormat game)
    {
        ArgumentNullException.ThrowIfNull(deck);
        ArgumentNullException.ThrowIfNull(game);
        return deck.Format.HasCommander || game.HasCommander ? deck.Format : game;
    }

    /// <summary>The seats it is checked for: the table's, when the format offers it.</summary>
    public static int Seats(MatchFormat format, int table)
    {
        ArgumentNullException.ThrowIfNull(format);
        return format.SeatCounts.Contains(table) ? table : format.SeatCounts[0];
    }

    /// <summary>The deck as a picker offers it: available, or with the reason it starts no
    /// game.</summary>
    /// <param name="check">The answer for <see cref="CheckFormat"/>, or null before there is
    /// one.</param>
    /// <param name="failed">There will be no answer: the check failed.</param>
    public static DeckAvailability Of(SavedDeck deck, DeckImportResult? check, MatchFormat game, bool failed = false)
    {
        ArgumentNullException.ThrowIfNull(deck);
        ArgumentNullException.ThrowIfNull(game);
        var whole = DeckAvailability.Whole(DeckKey.Saved(deck.Id), deck.Main.Sum(l => l.Count));
        var format = CheckFormat(deck, game);
        if (check == null)
        {
            var waiting = failed ? NotChecked : Checking;
            return whole with { Illegal = new IllegalInFormat(format.Name, [waiting]) { Headline = waiting } };
        }
        if (check.Deck != null) return whole;

        var refused = check.Refused.Sum(r => r.Copies);
        var problems = check.Illegalities.Concat(check.Refused.Select(r => $"{r.Copies} {r.Name}: {r.Why}")).ToList();
        if (problems.Count == 0) problems.Add("The deck check refuses this list.");
        var illegal = new IllegalInFormat(check.Format.Name, problems);
        if (check.Illegalities.Count == 0 && refused > 0)
            illegal = illegal with { Headline = $"{refused} {(refused == 1 ? "card" : "cards")} can't be played yet" };
        return whole with { Illegal = illegal };
    }

    /// <summary>What a deck chosen in one kind of format says in a game of the other (a Commander
    /// deck is played in its own format, #188); null when the game's format can take it.</summary>
    public static DeckAvailability? OtherKind(SavedDeck deck, MatchFormat game)
    {
        ArgumentNullException.ThrowIfNull(deck);
        ArgumentNullException.ThrowIfNull(game);
        if (deck.Format.HasCommander == game.HasCommander && (!game.HasCommander || deck.Format == game)) return null;
        var headline = $"This is a {deck.Format.Name} deck. Choose that format to play it.";
        return DeckAvailability.Whole(DeckKey.Saved(deck.Id), deck.Main.Sum(l => l.Count)) with
        {
            Illegal = new IllegalInFormat(game.Name, [headline]) { Headline = headline },
        };
    }
}
