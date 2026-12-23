namespace Majik.Client.Ui.Decks;

/// <summary>How a deck choice names a player's own deck, beside the built-in decks' names.</summary>
public static class DeckKey
{
    private const string Prefix = "saved:";

    public static string Saved(string id) => Prefix + id;

    public static bool IsSaved(string? key) => key?.StartsWith(Prefix, StringComparison.Ordinal) == true;

    /// <summary>The saved deck's id, or null for a built-in deck's name.</summary>
    public static string? IdOf(string? key) => IsSaved(key) ? key![Prefix.Length..] : null;
}
