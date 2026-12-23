using System.Text.Json;
using Majik.Client.Presentation.Match;
using Majik.Core.Api.Dtos;

namespace Majik.Client.Ui.Board;

/// <summary>
/// Which other player's side of the table is drawn at full size across from the viewer's
/// (majik.client#190). The match view is a list of players; the layout takes "the viewer's side" and
/// "a shown player's side", and this is the one place that says who is shown. A two-player game
/// has one other player, who is always shown.
/// </summary>
public static class TableFocus
{
    /// <summary>The shown player: <paramref name="pinned"/> while that player is another player at
    /// the table, else the first other player in turn order who is still in the game, else the
    /// first other player. An empty player (id <see cref="Guid.Empty"/>) when the viewer sits alone
    /// (before the first snapshot).</summary>
    public static PlayerView Shown(MatchView view, Guid? pinned = null)
    {
        ArgumentNullException.ThrowIfNull(view);
        var others = view.Others;
        if (pinned is Guid id && others.FirstOrDefault(p => p.Id == id) is { } kept) return kept;
        return others.FirstOrDefault(p => !p.HasLost) ?? others.FirstOrDefault() ?? PlayerView.Empty(Guid.Empty);
    }

    /// <summary>The table has more other players than the one shown, so the screen offers the choice.</summary>
    public static bool HasChoice(MatchView view)
    {
        ArgumentNullException.ThrowIfNull(view);
        return view.Others.Count > 1;
    }

    /// <summary>A spell of the viewer's is still being cast (CR 601.2a-h).</summary>
    public static bool Casting(MatchView view)
    {
        ArgumentNullException.ThrowIfNull(view);
        return view.Stack.Any(s => s.IsBeingCast && s.ControllerId == view.ViewerId);
    }
}

/// <summary>What the screen knows when the focus is decided, besides the view.</summary>
/// <param name="Blocking">The player whose attackers you are declaring blockers against (CR 509.1).</param>
/// <param name="Asked">A prompt is waiting for your answer (not one the client answers itself).</param>
/// <param name="Held">A choice of yours is half made, or the pointer is over the shown board.</param>
public sealed record FocusAsk(Guid? Blocking = null, bool Asked = false, bool Held = false);

/// <summary>
/// Which board is shown as the game goes on (table layout design, 2026-12-08). First match wins:
/// your block prompt, your pin, whoever is attacking you, the controller of the top object of the
/// stack when you are asked to act, the active player, else the board already shown. A board picked
/// with "Show board" (<see cref="Look"/>) stays until those rules give a different answer; a pin
/// stays until unpinned or that player leaves (CR 800.4a).
/// </summary>
public sealed class BoardFocus
{
    private Guid _shown;
    private Guid? _answer;
    private (int Turn, Guid Attacker)? _attackingYou;

    /// <summary>The pinned player, or null.</summary>
    public Guid? Pinned { get; private set; }

    /// <summary>The shown player, as decided by the last <see cref="Update"/>.</summary>
    public PlayerView Shown(MatchView view) => TableFocus.Shown(view, _shown);

    /// <summary>Who attacks whom is only in the events (the snapshot does not say), so note an
    /// attack on you or on a permanent of yours as it is declared (CR 508.1b).</summary>
    public void Observe(IReadOnlyList<EventDto> events, MatchView view)
    {
        ArgumentNullException.ThrowIfNull(events);
        ArgumentNullException.ThrowIfNull(view);
        var yours = view.You.Battlefield.Select(c => c.InstanceId).ToHashSet();
        foreach (var e in events.Where(e => e.Type == "AttackersDeclaredEvent"))
        {
            var atYou = e.Payload.TryGetProperty("attackers", out var attackers) && attackers.EnumerateArray().Any(a =>
                Id(a, "defendingPlayerId") == view.ViewerId || Id(a, "defendingPermanentId") is Guid p && yours.Contains(p));
            _attackingYou = atYou && Id(e.Payload, "attackingPlayerId") is Guid who ? (view.TurnNumber, who) : null;
        }
    }

    private static Guid? Id(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v)
        && v.ValueKind == JsonValueKind.String && v.TryGetGuid(out var id) ? id : null;

    /// <summary>Apply the rule to the view as it is now.</summary>
    public void Update(MatchView view, FocusAsk ask)
    {
        ArgumentNullException.ThrowIfNull(view);
        ArgumentNullException.ThrowIfNull(ask);
        var others = view.Others;
        bool Playing(Guid id) => others.Any(p => p.Id == id && !p.HasLost);
        if (Pinned is Guid left && !Playing(left)) Pinned = null;
        if (ask.Blocking is Guid blocking && others.Any(p => p.Id == blocking))
        {
            _shown = blocking;
            return;
        }
        if (!Playing(_shown)) _shown = TableFocus.Shown(view).Id;
        if (ask.Held) return;
        Guid? attacker = _attackingYou is (var turn, var who) && turn == view.TurnNumber && view.ActivePlayerId == who
            && PhaseTrack.Segments.ElementAtOrDefault(PhaseTrack.SegmentOf(view.Phase)) == "Combat" && Playing(who) ? who : null;
        Guid? caster = ask.Asked && view.Stack.Count > 0 && view.Stack[0].ControllerId is Guid by && Playing(by) ? by : null;
        var answer = attacker ?? caster ?? (Playing(view.ActivePlayerId) ? view.ActivePlayerId : (Guid?)null);
        if (Pinned is Guid pinned) _shown = pinned;
        else if (answer is Guid next && answer != _answer) _shown = next;
        _answer = answer;
    }

    /// <summary>"Show board": draw this player's side now. Moves the pin when there is one.</summary>
    public void Look(Guid playerId, MatchView view)
    {
        ArgumentNullException.ThrowIfNull(view);
        if (view.Others.All(p => p.Id != playerId)) return;
        _shown = playerId;
        if (Pinned != null) Pinned = playerId;
    }

    /// <summary>Pin the shown board, or unpin it (the next <see cref="Update"/> follows the game again).</summary>
    public void TogglePin()
    {
        if (Pinned != null)
        {
            Pinned = null;
            _answer = null;
        }
        else if (_shown != Guid.Empty) Pinned = _shown;
    }
}
