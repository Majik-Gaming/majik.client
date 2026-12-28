using Majik.Client.Presentation.Prompts;

namespace Majik.Client.Ui.Interaction;

/// <summary>Where a prompt is answered on screen.</summary>
public enum PromptSurface
{
    /// <summary>On the board itself: click highlighted cards, players or stack objects;
    /// the action cluster carries the buttons (priority, targets, attackers, blockers, mana).</summary>
    Board,

    /// <summary>Modal pattern 1: a row of cards plus buttons (mulligan, bottom cards,
    /// reveal-and-choose, card choices).</summary>
    ModalRow,

    /// <summary>The zone fan (#166): the zone's cards spread in an arc across the table, with no
    /// window (library search; card picks from a graveyard or exile).</summary>
    Fan,

    /// <summary>Modal pattern 2: sort cards into two piles (scry, surveil, split into piles).</summary>
    ModalPiles,

    /// <summary>Modal pattern 3: an ordered or selectable list (modes, trigger order, ordered
    /// picks, non-card choices).</summary>
    ModalList,

    /// <summary>Which floating mana pays (CR 601.2h): a window with a stepper for each kind.</summary>
    ManaUnits,

    /// <summary>Number entry: X, or damage divided among targets.</summary>
    Number,

    /// <summary>Search the card pool or choose a name already seen in this game.</summary>
    CardName,

    /// <summary>A yes/no question.</summary>
    Question,

    /// <summary>A prompt the client cannot answer (unknown shape, or a required pick with
    /// nothing offered): shows its text, logs it and offers Concede.</summary>
    Unknown,
}

public static class PromptSurfaces
{
    public static PromptSurface For(PromptModel prompt)
    {
        ArgumentNullException.ThrowIfNull(prompt);
        // A targets prompt with no candidates stays on the board (free selection, the engine
        // validates); every other empty required pick is a dead end the player can only concede.
        if (prompt.IsEmptyRequired && prompt is not TargetsPrompt) return PromptSurface.Unknown;
        return prompt switch
        {
            PayManaPrompt { FloatingChoice: not null } => PromptSurface.ManaUnits,
            PriorityPrompt or TargetsPrompt or AttackersPrompt or BlockersPrompt or PayManaPrompt => PromptSurface.Board,
            LibraryPickPrompt => PromptSurface.Fan,
            MulliganPrompt or BottomCardsPrompt or RevealPrompt => PromptSurface.ModalRow,
            ScryPrompt or SurveilPrompt => PromptSurface.ModalPiles,
            ModePrompt or OrderTriggersPrompt => PromptSurface.ModalList,
            ChooseXPrompt or DamageDivisionPrompt => PromptSurface.Number,
            YesNoPrompt => PromptSurface.Question,
            CardNamePrompt => PromptSurface.CardName,
            ChoicePrompt c => ForChoice(c),
            _ => PromptSurface.Unknown,
        };
    }

    private static PromptSurface ForChoice(ChoicePrompt c)
    {
        if (c.IsYesNo) return PromptSurface.Question;
        if (Is(c, "SplitIntoPiles")) return PromptSurface.ModalPiles;
        if (c.IsOrderAll || Is(c, "OrderedPickN")) return PromptSurface.ModalList;
        // Cards in a graveyard or exile are picked in the zone fan (#153).
        if (ZoneFan.Opens(c)) return PromptSurface.Fan;
        // Card options show as cards; anything else (players, piles, values) as a list.
        return c.Cards.Count > 0 && c.Options.All(o => c.Cards.Any(card => card.InstanceId == o.Id))
            ? PromptSurface.ModalRow
            : PromptSurface.ModalList;
    }

    private static bool Is(ChoicePrompt c, string kind) => string.Equals(c.Kind, kind, StringComparison.OrdinalIgnoreCase);

    /// <summary>The engine offers a cancel at this prompt (any casting step).</summary>
    public static bool CanCancelCast(PromptModel prompt) => prompt.CanCancelCast;
}
