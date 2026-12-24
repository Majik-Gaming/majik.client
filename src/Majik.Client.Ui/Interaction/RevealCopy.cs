using Majik.Client.Presentation.Match;

namespace Majik.Client.Ui.Interaction;

/// <summary>
/// #164: the words of a reveal or look notice (<see cref="RevealNotice"/>), literal about who sees what:
/// "You look at your library" (a look is only yours), "Bot reveals from their hand" (a reveal is public,
/// CR 701.20). Display only: no engine answer is involved.
/// </summary>
public static class RevealCopy
{
    /// <summary>The one answer: it closes the notice (Enter, Space and Esc do the same).</summary>
    public const string Ok = "OK";

    /// <summary>The line above the title: "Look" or "Revealed".</summary>
    public static string Eyebrow(RevealNotice notice) => notice.Kind == RevealKind.Look ? "Look" : "Revealed";

    /// <summary>"You look at your library", "You look at Bot's hand", "You reveal from your hand", "Bot reveals from their hand".</summary>
    public static string Title(RevealNotice notice, Guid viewerId, Func<Guid, string?> nameOf)
    {
        var yours = notice.PlayerId == viewerId;
        var who = yours ? "your" : $"{Name(notice.PlayerId, nameOf)}'s";
        var zone = Zone(notice.From);
        if (notice.Kind == RevealKind.Look) return $"You look at {who} {zone}";
        return yours
            ? $"You reveal from your {zone}"
            : $"{Name(notice.PlayerId, nameOf)} reveals from their {zone}";
    }

    /// <summary>Heads the question a look became (no notice of its own): "You look at Bot's hand: choose a card".</summary>
    public static string Question(RevealNotice look, Guid viewerId, Func<Guid, string?> nameOf) =>
        $"{Title(look, viewerId, nameOf)}: choose a card";

    /// <summary>"1 card" / "5 cards".</summary>
    public static string Sub(RevealNotice notice) => notice.Cards.Count == 1 ? "1 card" : $"{notice.Cards.Count} cards";

    private static string Name(Guid id, Func<Guid, string?> nameOf) => nameOf(id) is { Length: > 0 } n ? n : "Another player";

    private static string Zone(string from) => from.Length == 0 ? "cards" : from.ToLowerInvariant();
}
