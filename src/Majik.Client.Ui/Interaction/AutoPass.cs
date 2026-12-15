using Majik.Client.Presentation.Match;
using Majik.Client.Presentation.Prompts;
using Majik.Client.Ui.Board;

namespace Majik.Client.Ui.Interaction;

/// <summary>
/// The client's pass preference, on top of the engine's own auto-pass (which already skips
/// windows where passing is the only legal action). The engine still stops whenever an
/// untapped land could make mana, so the client passes for the player when the engine's own
/// action list offers nothing but mana abilities: no land to play, no card to cast, no other
/// ability, no face-down permanent to turn up. Not rules logic: it reads only the lists in the prompt. The player keeps control
/// with Full control (never pass for me) and phase stops (stop at that step of the bot's turn).
/// </summary>
public static class AutoPass
{
    public static bool ShouldPass(PriorityPrompt prompt, MatchView view, bool fullControl, IReadOnlySet<string> phaseStops)
    {
        ArgumentNullException.ThrowIfNull(prompt);
        ArgumentNullException.ThrowIfNull(view);
        if (fullControl || !prompt.HasActionList) return false;
        // A face-down permanent you can turn up (CR 116.2b) is an action too: a window whose only action
        // is that one is never passed for you (engine #6129; it is no ability, so it is not in Abilities).
        if (prompt.HasNonManaAction) return false;
        var segment = PhaseTrack.SegmentOf(view.Phase);
        if (!view.IsYourTurn && segment >= 0 && phaseStops.Contains(PhaseTrack.Segments[segment])) return false;
        return true;
    }
}

/// <summary>Words for the priority prompt's action cluster.</summary>
public static class PriorityCopy
{
    private const string AnotherPlayer = "Another player";

    // CR 117.4: the top object resolves once every player has passed in succession. With one other
    // player that is their name; at a larger table it is everyone else.
    private static string EveryoneElse(MatchView view) =>
        view.Others is [var only] ? only.ShortName : "everyone else";

    /// <summary>Heading: what the window is about.</summary>
    public static string Heading(PriorityPrompt prompt, MatchView view)
    {
        // Literal: whose object is on top and what passing does (CR 117.4: it resolves once
        // every player passes in succession).
        if (view.Stack.Count > 0)
        {
            var top = view.Stack[0];
            return top.ControllerId == view.ViewerId
                ? $"Your {top.Description} resolves if {EveryoneElse(view)} passes too"
                : $"{view.OtherName(top.ControllerId) ?? AnotherPlayer}'s {top.Description} will resolve if you pass";
        }
        if (!prompt.HasNonManaAction)
            return view.IsYourTurn ? $"{PhaseTrack.StepName(view.Phase)}: nothing to play" : $"{view.OtherName(view.ActivePlayerId) ?? AnotherPlayer}'s turn: {PhaseTrack.StepName(view.Phase).ToLowerInvariant()}";
        return view.IsYourTurn ? $"Your turn: {PhaseTrack.StepName(view.Phase).ToLowerInvariant()}" : "Your move";
    }

    /// <summary>The line under the heading. Built only from the prompt's legal actions: it says
    /// "click a glowing card" only when a card in hand can be played; when only a permanent's
    /// ability can be used, it names that permanent.</summary>
    public static string Hint(PriorityPrompt prompt, MatchView view)
    {
        var piles = PickHomes.LitPiles(prompt, view);
        var piled = piles.SelectMany(p => PickHomes.InPile(prompt, view, p.OwnerId, p.Zone)).ToHashSet();
        var fromHand = prompt.PlayableLandIds.Concat(prompt.CastableCardIds).Any(id => !piled.Contains(id));
        var sources = AbilitySources(prompt, view);
        var turnUp = prompt.TurnUpOptions is { Count: > 0 };
        // A lit graveyard or exile pile is named (#153).
        if (piles.Count > 0)
        {
            var where = PickHomes.PileNames(piles, view);
            var lit = "Your lit" + where["your".Length..];
            if (!fromHand)
                return $"Open your lit{where["your".Length..]} to {(view.Stack.Count > 0 ? "respond" : "play")} from {(piles.Count == 1 ? "it" : "them")}, or pass.";
            return (view.Stack.Count > 0 ? "Click a glowing card to respond first, or pass." : "Click a glowing card to play it, or pass.")
                + $" {lit} {(piles.Count == 1 ? "has" : "have")} more.";
        }
        if (view.Stack.Count > 0)
            return fromHand ? "Click a glowing card to respond first, or pass."
                : sources.Length > 0 ? $"Use {sources} to respond, or pass to let it resolve."
                : prompt.Abilities.Any(a => a.Kind != "Mana") ? "Click a glowing card to respond first, or pass."
                : turnUp ? TurnUpHint + ", or pass to let it resolve."
                : "Pass to let it resolve.";
        return fromHand ? "Click a glowing card to play it, or pass."
            : sources.Length > 0 ? $"Nothing to play: pass, or use {sources}."
            : turnUp ? "Nothing to play: pass, or " + char.ToLowerInvariant(TurnUpHint[0]) + TurnUpHint[1..] + "."
            : Hint(prompt);
    }

    // CR 116.2b: a special action, taken at once whenever you have priority; nobody can respond to it.
    private const string TurnUpHint = "Click a glowing face-down permanent to turn it face up (nothing goes on the stack)";

    // "Bloodstained Mire" or "Bloodstained Mire or Wooded Foothills": the permanents whose
    // non-mana abilities the prompt offers.
    private static string AbilitySources(PriorityPrompt prompt, MatchView view)
    {
        var names = prompt.Abilities.Where(a => a.Kind != "Mana")
            .Select(a => view.FindCard(a.PermanentInstanceId)?.Name)
            .Where(n => !string.IsNullOrEmpty(n)).Distinct().Take(3).ToList();
        return string.Join(" or ", names);
    }

    public static string Hint(PriorityPrompt prompt) =>
        prompt.HasNonManaAction
            ? "Click a glowing card to play it, or pass."
            : "Pass to move on.";

    /// <summary>The big button. It always passes priority; it says "Resolve" only when the top
    /// object is yours (then resolving is what you are asking for). What an empty-stack pass leads
    /// to is not in the prompt data, so it stays "Pass".</summary>
    public static string Primary(MatchView view) =>
        view.Stack.Count > 0 && view.Stack[0].ControllerId == view.ViewerId ? "Resolve" : "Pass";
}
