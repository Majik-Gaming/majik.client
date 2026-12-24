using Majik.Client.Presentation.Prompts;
using Majik.Client.Ui.Board;
using Majik.Core.Api.Dtos;

namespace Majik.Client.Ui.Interaction;

/// <summary>
/// The player's state in a zone fan (#166, #153): which card the magnifier is on and which are
/// chosen, and so how each card looks. The cards that can be chosen are the prompt's; no legality
/// is decided here. A click chooses that card alone; a controller that picks several keeps its own
/// selection and <see cref="Mark"/>s it.
/// </summary>
public sealed class FanPick
{
    private readonly IReadOnlyList<Guid> _cards;
    private readonly IReadOnlySet<Guid> _choosable;
    private readonly CardGlow _offer;
    private readonly bool _glowAll, _dims, _returnsToChosen;
    private List<Guid> _chosen = [];

    /// <param name="offer">The glow of a card that can be chosen: cyan for a pick, gold for a cast.</param>
    /// <param name="glowAll">Glow every choosable card, even when all are (a cast; a pick that
    /// stands beside lit permanents).</param>
    /// <param name="dims">Dim what cannot be chosen (not while browsing).</param>
    /// <param name="returnsToChosen">The magnifier goes back to the chosen card when the pointer
    /// leaves (not when the fan stands over a live board).</param>
    public FanPick(IReadOnlyList<Guid> cards, IReadOnlySet<Guid> choosable, CardGlow offer = CardGlow.Selectable,
        bool glowAll = false, bool dims = true, bool returnsToChosen = true)
    {
        ArgumentNullException.ThrowIfNull(cards);
        ArgumentNullException.ThrowIfNull(choosable);
        _cards = cards;
        _choosable = choosable;
        _offer = offer;
        _glowAll = glowAll;
        _dims = dims;
        _returnsToChosen = returnsToChosen;
        // With every card choosable there is nothing to single out: none rises, none dims.
        var all = cards.All(choosable.Contains);
        Risen = all ? new HashSet<int>() : Enumerable.Range(0, cards.Count).Where(Choosable).ToHashSet();
    }

    /// <summary>The card under the magnifier and in the preview, or null.</summary>
    public int? FocusedIndex { get; private set; }

    /// <summary>The card chosen last, or null.</summary>
    public Guid? Selected => _chosen.Count > 0 ? _chosen[^1] : null;

    public int? SelectedIndex => Selected is Guid id ? IndexOf(id) : null;

    /// <summary>The chosen cards' places in the fan.</summary>
    public IReadOnlySet<int> ChosenIndices => _chosen.Select(IndexOf).OfType<int>().ToHashSet();

    /// <summary>The cards lifted out of the arc.</summary>
    public IReadOnlySet<int> Risen { get; }

    public bool Choosable(int index) => _choosable.Contains(_cards[index]);

    public bool Rises(int index) => Risen.Contains(index);

    public bool Dimmed(int index) => _dims && !Choosable(index);

    public bool IsChosen(int index) => _chosen.Contains(_cards[index]);

    /// <summary>Gold for a chosen card, else the offer glow on one that stands out.</summary>
    public CardGlow Glow(int index) => IsChosen(index) ? CardGlow.Playable
        : Choosable(index) && (_glowAll || Rises(index)) ? _offer : CardGlow.None;

    /// <summary>The controller's selection, in the order made.</summary>
    public void Mark(IEnumerable<Guid> chosen)
    {
        ArgumentNullException.ThrowIfNull(chosen);
        _chosen = chosen.ToList();
    }

    /// <summary>The pointer is on card <paramref name="index"/>, or left the cards (null): then the
    /// magnifier goes back to the chosen card, else away.</summary>
    public void PointAt(int? index) => FocusedIndex = index ?? (_returnsToChosen ? SelectedIndex : null);

    /// <summary>The card a click takes, the pointer being on card <paramref name="under"/> (null:
    /// none, so none is taken): the one previewed, which the keys may have moved under a resting
    /// pointer.</summary>
    public int? Taken(int? under) => under is int u ? FocusedIndex ?? u : null;

    /// <summary>Wheel or arrow keys: one card on. The first step lands on the first choosable card.</summary>
    public void Step(int delta)
    {
        if (_cards.Count == 0) return;
        if (FocusedIndex is not int at)
        {
            FocusedIndex = Enumerable.Range(0, _cards.Count).Where(Choosable).FirstOrDefault();
            return;
        }
        FocusedIndex = Math.Clamp(at + delta, 0, _cards.Count - 1);
    }

    /// <summary>A click on card <paramref name="index"/>: chooses it when it can be chosen.</summary>
    public bool Click(int index)
    {
        if (index < 0 || index >= _cards.Count || !Choosable(index)) return false;
        _chosen = [_cards[index]];
        FocusedIndex ??= index;
        return true;
    }

    /// <summary>Enter: choose the focused card when it can be chosen.</summary>
    public bool SelectFocused() => FocusedIndex is int i && Click(i);

    private int? IndexOf(Guid id)
    {
        for (var i = 0; i < _cards.Count; i++)
            if (_cards[i] == id) return i;
        return null;
    }
}

/// <summary>The words over a fan.</summary>
public static class FanCopy
{
    public const string LibraryEyebrow = "Search your library";

    public const string ChooseACard = "Choose a card";

    /// <summary>Over a pick among cards looked at (CR 701.20e), which is no search.</summary>
    public static string LookEyebrow(int cards) => cards == 1 ? "You look at 1 card" : $"You look at {cards} cards";

    /// <summary>The line under the buttons. Cards only glow when some can be chosen and others not.</summary>
    public static string Hint(int choosable, int total, bool deck = true) =>
        (deck ? "Move along the deck to riffle" : "Move along the cards to riffle") + " · wheel or ← → to step"
        + (choosable == 0 ? "" : choosable < total ? " · click a glowing card" : " · click a card to choose it");

    public static string LibrarySub(int choosable, int total) =>
        choosable == 0 ? "Nothing here can be chosen."
        : choosable < total ? $"{choosable} of {total} cards can be chosen. {(choosable == 1 ? "It rises" : "They rise")} out of the deck."
        : total == 1 ? "The 1 card in your library can be chosen."
        : $"Any of your {total} cards can be chosen.";

    /// <summary>The sub-line over a graveyard / exile pick.</summary>
    public static string ZoneSub(int choosable, int total) =>
        choosable == 0 ? "Nothing here can be chosen."
        : choosable < total ? $"{choosable} of {total} cards can be chosen. {(choosable == 1 ? "It rises" : "They rise")}."
        : total == 1 ? "The 1 card here can be chosen."
        : $"Any of the {total} cards can be chosen.";

    /// <summary>How far a pick of several has got: "2 of up to 2".</summary>
    public static string Counter(int picked, int min, int? max) =>
        max is not int most ? $"{picked} chosen"
        : min == 0 ? $"{picked} of up to {most}"
        : min == most ? $"{picked} of {most}"
        : $"{picked} of {min} to {most}";

    /// <summary>The confirm button of a card pick from a pile.</summary>
    public static string ChoiceConfirm(IReadOnlyList<string> picked, int min, int max)
    {
        ArgumentNullException.ThrowIfNull(picked);
        var n = picked.Count;
        if (n == 0) return min == 0 ? "Choose none" : min == 1 ? ChooseACard : $"Choose {min} cards";
        if (n < min) return $"Choose {min - n} more";
        return n == 1 ? $"Choose {picked[0]}" : $"Choose {n} cards";
    }

    /// <summary>Under the title of a pile opened to look at.</summary>
    public static string BrowseSub(int total) => total == 1 ? "1 card." : $"{total} cards, the newest on the right.";

    /// <summary>The hint while browsing; <paramref name="verb"/> ("cast", "use") when some card
    /// there can be acted on.</summary>
    public static string BrowseHint(string? verb) =>
        (verb == null ? "Move along the cards · wheel or ← → to step" : $"Click a glowing card to {verb} it · wheel or ← → to step")
        + " · click away or press Esc to close";

    public static string Take(string name) => $"Take {name}";
}

/// <summary>Several picks in a row keep one fan open: the next prompt is of the same kind and its
/// cards are in the same zone(s) of the same owner(s) (design 2026-12-06).</summary>
public static class FanContinuity
{
    public static bool Continues(PromptModel? previous, PromptModel? next)
    {
        if (previous == null || next == null || previous.GetType() != next.GetType()) return false;
        var before = Places(previous);
        return before.Count > 0 && before.SetEquals(Places(next));
    }

    private static HashSet<(string?, Guid?)> Places(PromptModel prompt) =>
        (prompt is LibraryPickPrompt l ? l.Library.Concat(l.Candidates) : ZoneFan.PileCandidates(prompt))
            .Select((CardSnapshotDto c) => (c.Zone, c.OwnerId)).ToHashSet();
}
