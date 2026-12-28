using Majik.Core.Api.Dtos;
using Majik.Client.Presentation.Prompts;

namespace Majik.Client.Presentation.Match;

/// <summary>
/// What to tell the player while nothing is asked of them. Built only from the snapshot's
/// <see cref="MatchView.PriorityPlayerId"/>, the stack, the viewer's pending prompt and what the
/// latest events said; never from whose turn it is.
/// </summary>
public static class EngineActivity
{
    /// <summary>The activity the event <paramref name="e"/> shows the engine doing, or
    /// <paramref name="previous"/> when it says nothing new.</summary>
    public static string? After(EventDto e, string? previous, Func<Guid, string?> nameOf)
    {
        ArgumentNullException.ThrowIfNull(e);
        var p = e.Payload;
        string Described() => GameLog.Str(p, "cardName") is { Length: > 0 } c ? c
            : GameLog.Str(p, "description") is { Length: > 0 } d ? d
            : GameLog.Id(p, "stackId") is Guid id && nameOf(id) is { Length: > 0 } n ? n : "an object";
        return e.Type switch
        {
            "StackObjectResolvedEvent" => $"Resolving {Described()}",
            "TriggeredAbilityTriggeredEvent" => "Triggers going on the stack",
            "StackObjectAddedEvent" when GameLog.Str(p, "kind") == "TriggeredAbility" => "Triggers going on the stack",
            "SpellCastEvent" => $"Casting {Described()}",
            "CombatDamageDealtEvent" => "Dealing combat damage",
            "AttackersDeclaredEvent" => "Declaring attackers",
            "BlockersDeclaredEvent" => "Declaring blockers",
            "StateBasedActionExecutedEvent" => "Checking state-based actions",
            "TurnStartedEvent" => "Starting the turn",
            "StepStartedEvent" => $"{GameLog.Humanize(GameLog.Str(p, "step") ?? "Next")} step",
            _ => previous,
        };
    }

    /// <summary>The waiting line (title, detail), or null while the viewer has a prompt to
    /// answer (the prompt's own UI speaks then).</summary>
    public static (string Title, string Detail)? Waiting(MatchView view, PromptModel? prompt, string? activity,
        Guid? cardNameChooser = null)
    {
        ArgumentNullException.ThrowIfNull(view);
        if (prompt != null && prompt.PlayerId == view.ViewerId) return null;
        if (view.OtherName(cardNameChooser) is { } chooser) return ($"{chooser} is choosing a card name…", "");
        // Whoever it is, by id: the caster of the spell being cast, then the priority holder.
        if (view.Stack.Count > 0 && view.Stack[0] is { IsBeingCast: true } casting && view.OtherName(casting.ControllerId) is { } caster)
            return ($"{caster} is casting {casting.Description}", "Choosing targets and paying costs.");
        if (view.OtherName(view.PriorityPlayerId) is { } holder)
            return ($"{holder} is deciding…", view.Stack.Count > 0
                ? $"It may respond to {view.Stack[0].Description}."
                : "You will be asked when you can respond.");
        return (view.PriorityPlayerId == null && activity is { Length: > 0 } a ? a : "Working…", "");
    }
}
