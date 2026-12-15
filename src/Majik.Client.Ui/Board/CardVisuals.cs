using Majik.Client.Presentation.Match;
using Majik.Client.Presentation.Prompts;

namespace Majik.Client.Ui.Board;

/// <summary>The glow around a card. Meaning is fixed (spec art direction): gold = playable now,
/// cyan = selectable / targetable, bright cyan = the one under the pointer or chosen,
/// ember = attacking or on the stack, green = assigned blocker.</summary>
public enum CardGlow { None, Playable, Selectable, Chosen, Attacking, Blocking }

/// <summary>Which part of the board a card is drawn in.</summary>
/// <summary>Where a card node is. <see cref="ShownHand"/>: a card in the shown player's hand revealed to
/// the viewer (CR 701.20), face up in the hidden-hand row. <see cref="Fan"/>: a card of a zone fan
/// (#166): name and art, no badges (the large preview shows the rest).</summary>
/// <summary><see cref="BoardZone.Command"/>: a commander in a player's command zone, on their plate
/// (#187): clicked like a hand card, no plaque.</summary>
public enum BoardZone { Hand, Battlefield, Stack, Modal, ShownHand, Fan, Command }

/// <summary>How a card looks by default, from the view's highlight alone.</summary>
/// <param name="Slight">The dim is only because the permanent is tapped: a light dim, so a
/// tapped card stays recognisable (tapped means rotated).</param>
/// <param name="Refused">The engine refuses the card (#52, <see cref="RefusedCard"/>): grey (no
/// colour left) and darker than a dimmed card, so it does not read as "not now".</param>
public readonly record struct CardLook(CardGlow Glow, bool Dim, bool Slight = false, bool Refused = false);

/// <summary>Combat colours (CR 508 / 509), by the fixed meaning: a creature that can attack or
/// block is actionable (gold); a declared attacker is ember; an assigned blocker is green; the
/// attackers an armed blocker may block are its targets (cyan).</summary>
public static class CombatGlow
{
    public static CardGlow Attacker(bool declared) => declared ? CardGlow.Attacking : CardGlow.Playable;

    public static CardGlow Blocker(bool assigned) => assigned ? CardGlow.Blocking : CardGlow.Playable;

    public const CardGlow AttackerToBlock = CardGlow.Selectable;
}

public static class CardVisuals
{
    /// <summary>
    /// <list type="bullet">
    /// <item>Playable → gold, except a permanent whose only offered abilities are mana abilities:
    ///   lands would otherwise glow at every priority window (they are still clickable).</item>
    /// <item>Selectable → cyan; Attacking → ember.</item>
    /// <item>Dimmed: tapped permanents; hand cards you cannot play while you are being asked
    ///   something; battlefield cards a pick prompt does not offer.</item>
    /// <item>Refused (#52): a hand card the engine refuses and the prompt does not offer, with or
    ///   without a prompt.</item>
    /// </list>
    /// </summary>
    public static CardLook Default(CardView card, BoardZone zone, PromptModel? prompt)
    {
        ArgumentNullException.ThrowIfNull(card);
        switch (card.Highlight)
        {
            case CardHighlight.Playable when zone == BoardZone.Battlefield && IsManaOnly(card, prompt):
                return new CardLook(CardGlow.None, card.Tapped, card.Tapped);
            case CardHighlight.Playable:
                return new CardLook(CardGlow.Playable, false);
            case CardHighlight.Selectable:
                return new CardLook(CardGlow.Selectable, false);
            case CardHighlight.Attacking:
                return new CardLook(CardGlow.Attacking, false);
        }
        if (RefusedCard.LooksRefused(card, zone)) return new CardLook(CardGlow.None, true, Refused: true);
        var pick = prompt is TargetsPrompt or AttackersPrompt or BlockersPrompt or DamageDivisionPrompt;
        var dim = zone switch
        {
            BoardZone.Hand => prompt != null,
            BoardZone.Battlefield => card.Tapped || pick,
            _ => false,
        };
        return new CardLook(CardGlow.None, dim, dim && zone == BoardZone.Battlefield && !pick);
    }

    /// <summary>A granted mana ability must not suppress the glow for a turn-up on the same permanent.</summary>
    public static bool IsManaOnly(CardView card, PromptModel? prompt = null) =>
        card.Activatable.Count > 0 && card.Activatable.All(a => a.Kind == "Mana")
        && (prompt as PriorityPrompt)?.TurnUpOptions?.Any(o => o.PermanentInstanceId == card.InstanceId) != true;
}
