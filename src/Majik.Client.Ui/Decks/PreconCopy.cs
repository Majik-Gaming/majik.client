using System.Globalization;
using Majik.Client.Presentation.Precons;
using Majik.Client.Session;

namespace Majik.Client.Ui.Decks;

/// <summary>The words of "Get precon decks".</summary>
public static class PreconCopy
{
    public const string Button = "Get precon decks";
    public const string Title = "Precon decks";

    public const string Source =
        "Deck lists come from MTGJSON (mtgjson.com), MIT licence, Copyright 2018 - Present, Zach Halpern. "
        + "Majik downloads the list of decks, then only the deck you add. Nothing about you or your decks is sent; "
        + "the site sees your internet address, as any website does.";

    public const string GettingList = "Getting the list of decks...";
    public const string Add = "Add";
    public const string Ready = "Ready";
    public const string ReadyHint = "Every card of this deck could be played when this version of Majik was made.";
    public const string InMyDecks = "In My decks";
    public const string NoMatch = "No deck matches the search.";
    public const string Choose = "Choose this deck";
    public const string AddCopy = "Add a copy";
    public const string TryAgain = "Try again";
    public const string NotSaved = "The deck could not be saved on this computer.";
    public const string NotChecked = "The deck could not be checked.";
    public const string SearchHint = "Search by name, set or year";

    private const int MostNamed = 3;

    public static string Getting(string name) => $"Getting {name}...";

    public static string Ask(string name) => $"You already have {name}. Add another copy?";

    /// <summary>Nothing was written: the deck is there. What the check says today is said too.</summary>
    /// <param name="seats">The players of the game it was checked for.</param>
    public static string AlreadyThere(string name, DeckImportResult result, int seats) =>
        Checked($"Already in My decks as {name}.", result, seats);

    public static string LeftOut(int entries) => entries == 1
        ? "1 entry of the list could not be read and is not shown."
        : $"{entries} entries of the list could not be read and are not shown.";

    /// <summary>Why the list or a deck could not be got at all.</summary>
    public static string Failed<T>(PreconAnswer<T> answer) where T : class
    {
        ArgumentNullException.ThrowIfNull(answer);
        return answer.Failure switch
        {
            PreconFailure.Offline => "MTGJSON could not be reached.",
            PreconFailure.TimedOut => "MTGJSON did not answer in time.",
            PreconFailure.HttpError => $"MTGJSON answered with an error ({answer.HttpStatus}).",
            PreconFailure.WrongChecksum => "The download arrived damaged: it does not match its checksum.",
            PreconFailure.TooLarge => "The download is larger than it should be, so it was not taken.",
            PreconFailure.NotSaved => "The download could not be saved on this computer.",
            _ => "The download could not be read.",
        };
    }

    /// <summary>A newer copy could not be got: why, and the day of the one used instead.</summary>
    public static string Old<T>(PreconAnswer<T> answer) where T : class
    {
        ArgumentNullException.ThrowIfNull(answer);
        var day = answer.FetchedAt?.ToLocalTime().ToString("d MMMM yyyy", CultureInfo.InvariantCulture);
        return $"{Failed(answer)} This is the copy saved on {day}.";
    }

    /// <summary>The cards of the list that can't be played: refused and unknown copies.</summary>
    public static int NotPlayable(DeckImportResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        return result.Refused.Sum(r => r.Copies) + result.Unknown.Sum(u => u.Count);
    }

    /// <summary>The check has nothing against the deck, for the seats it was made for.</summary>
    public static bool IsReady(DeckImportResult result) => NotPlayable(result) == 0 && result.Problems.Count == 0;

    /// <summary>What was added: how many of its cards can be played and where the rest are, any
    /// name nobody knows, and what else the deck check says.</summary>
    /// <param name="seats">The players of the game it was checked for: some cards are refused only
    /// at a larger table.</param>
    public static string Added(string name, DeckImportResult result, int seats) => Checked($"Added {name}.", result, seats);

    private static string Checked(string first, DeckImportResult result, int seats)
    {
        ArgumentNullException.ThrowIfNull(result);
        var total = result.MainCount + result.SideboardCount;
        var not = NotPlayable(result);
        var lines = new List<string>
        {
            IsReady(result) ? $"{first} All {total} cards can be played in a game of {seats} players."
                : not == 0 ? $"{first} No game can start with it yet."
                : $"{first} {total - not} of {total} cards can be played in a game of {seats} players. The other {not} "
                    + $"{(not == 1 ? "is" : "are")} under \"To fix\" in the deck builder.",
        };
        if (result.Unknown.Count > 0) lines.Add("Unknown: " + Some(result.Unknown.Select(u => u.Name)) + ".");
        if (result.Problems.Count > 0) lines.Add("The deck check says: " + Some(result.Problems));
        lines.AddRange(result.Notes);
        return string.Join('\n', lines);
    }

    private static string Some(IEnumerable<string> all)
    {
        var list = all.ToList();
        var shown = string.Join(", ", list.Take(MostNamed));
        return list.Count > MostNamed ? $"{shown} and {list.Count - MostNamed} more" : shown;
    }
}
