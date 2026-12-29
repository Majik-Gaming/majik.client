using Majik.Client.Presentation.Prompts;
using Majik.Core.Api.Dtos;

namespace Majik.Client.Presentation.Match;

/// <summary>
/// Snapshot (+ current prompt) → <see cref="MatchView"/>. Pure and deterministic. Highlights come
/// only from ids the prompt carries (legal actions, candidates, eligible attackers / blockers,
/// choice options); nothing is inferred from the board.
/// </summary>
public static class MatchViewBuilder
{
    /// <summary>Build the view of <paramref name="state"/> for <paramref name="viewerId"/>.</summary>
    /// <param name="prompt">The viewer's pending prompt, if any. A prompt for another seat adds no highlights.</param>
    public static MatchView Build(GameStateDto state, Guid viewerId, PromptModel? prompt)
    {
        ArgumentNullException.ThrowIfNull(state);
        var you = viewerId != Guid.Empty ? viewerId : state.YouPlayerId ?? Guid.Empty;
        if (prompt != null && prompt.PlayerId != you) prompt = null;
        var marks = Marks.From(prompt);
        // CR 903.3 — every commander of the game by card id (damage entries and the stack name one).
        var commanders = state.Players.SelectMany(p => p.Commanders ?? []).ToDictionary(c => c.CardId, c => c.Name);

        return new MatchView(
            GameId: state.GameId,
            ViewerId: you,
            TurnNumber: state.TurnNumber,
            Phase: state.Phase,
            ActivePlayerId: state.ActivePlayerId,
            PriorityPlayerId: prompt is PriorityPrompt ? you : state.PriorityPlayerId,
            // The snapshot's order is the seat order; every seat is built the same way.
            Players: state.Players.Select(p => Player(p, state, marks, commanders, isViewer: p.Id == you)).ToList(),
            // The wire stack is bottom-to-top (the engine's Stack.GetAll reverses its LIFO
            // array); the view is top first (CR 405.2: the last object put on resolves first).
            Stack: state.Stack.Reverse()
                .Select(s => new StackItemView(s.Id, s.Kind, s.ControllerId, s.Description, marks.Selectable.Contains(s.Id),
                    (s.Targets ?? []).Select(t => new StackTargetView(t.Id, t.Kind)).ToList(), s.IsBeingCast, s.SourceCardId,
                    s.RulesText, s.AbilityId)
                {
                    // A spell still being cast carries no card (engine #4118): its source id says
                    // which card it is.
                    IsCommander = s.Card is { } card ? card.IsCommander
                        : s.IsBeingCast && s.SourceCardId is Guid source && commanders.ContainsKey(source),
                })
                .ToList(),
            Seq: state.Seq)
        {
            LethalCommanderDamage = state.LethalCommanderDamage,
        };
    }

    private static PlayerView Player(PlayerDto p, GameStateDto state, Marks marks,
        IReadOnlyDictionary<Guid, string> commanders, bool isViewer)
    {
        // A mana prompt (CR 601.2g): your untapped permanents with a mana ability are the sources
        // you may pick (the prompt does not list them).
        var battlefield = p.Battlefield.Cards
            .Select(c => Card(c, marks, isViewer && marks.ManaSources && !c.Tapped && !string.IsNullOrEmpty(c.ProducedManaColors))
                with { OnBattlefield = true, ChosenCardName = c.IsFaceDown ? null : c.ChosenCardName })
            .ToList();
        return new PlayerView(
            Id: p.Id,
            Name: p.Name,
            Life: p.Life,
            HasLost: p.HasLost,
            Mana: p.Mana,
            IsActive: p.Id == state.ActivePlayerId,
            Hand: p.Hand.Cards.Select(c => Card(c, marks, isViewer && marks.HandSelectable) with { IsRevealed = HandReveal.IsRevealed(c, ownHand: isViewer) }).ToList(),
            // Layout split only: lands that are not creatures sit in the back row.
            Lands: battlefield.Where(c => c.IsLand && !c.IsCreature).ToList(),
            NonLands: battlefield.Where(c => !(c.IsLand && !c.IsCreature)).OrderByDescending(c => c.IsCreature).ToList(),
            Graveyard: p.Graveyard.Cards.Select(c => Card(c, marks)).ToList(),
            Exile: p.Exile.Cards.Select(c => Card(c, marks)).ToList(),
            LibraryCount: p.Library.Cards.Count,
            IsSelectable: marks.Selectable.Contains(p.Id))
        {
            PhasedOut = (p.PhasedOut ?? []).Select(c => new PhasedPermanentView(c.Id, c.CardName, c.IsFaceDown,
                c.ReturnSeatId, c.IsIndirect, c.RootId, c.IsToken)).ToList(),
            Command = (p.Command?.Cards ?? []).Select(c => Card(c, marks)).ToList(),
            Commanders = (p.Commanders ?? []).Select(c => new CommanderView(c.CardId, c.Name, c.CommandZoneCastTax)).ToList(),
            CommanderDamage = (p.CommanderDamage ?? [])
                .Select(d => new CommanderDamageView(d.CommanderId, commanders.GetValueOrDefault(d.CommanderId, "a commander"), d.Damage))
                .ToList(),
        };
    }

    private static CardView Card(CardSnapshotDto c, Marks marks, bool forceSelectable = false)
    {
        var highlight = c.InstanceId == Guid.Empty ? CardHighlight.None
            : marks.Playable.Contains(c.InstanceId) ? CardHighlight.Playable
            : forceSelectable || marks.Selectable.Contains(c.InstanceId) ? CardHighlight.Selectable
            : marks.Attacking.Contains(c.InstanceId) ? CardHighlight.Attacking
            : CardHighlight.None;
        return new CardView(
            c.InstanceId, c.Name, c.ManaCost, c.Types, c.Power, c.Toughness, c.Tapped, c.SummoningSickness,
            c.Counters ?? new Dictionary<string, int>(),
            c.Abilities,
            marks.Abilities.TryGetValue(c.InstanceId, out var abilities) ? abilities : [],
            (c.ImprintedCards ?? []).Select(i => Card(i, Marks.None)).ToList(),
            highlight,
            c.ProducedManaColors ?? "",
            c.IsFaceDown,
            c.FaceDownCard is { } real ? Card(real, Marks.None) : null,
            Keywords: c.Keywords,
            Colors: c.Colors,
            // #52 — the engine's verdict and words only; the client judges no card.
            NotPlayable: c.IsPlayable ? null
                : c.NotPlayableSummary ?? c.NotPlayableReason ?? CardView.RefusedWithoutReason,
            IsCommander: c.IsCommander,
            KeywordDetails: c.KeywordDetails)
        {
            IsToken = c.InstanceId != Guid.Empty && c.IsToken,
            Facts = string.Join('|', c.OwnerId, c.ChosenCreatureType,
                string.Join(' ', c.Supertypes ?? []), string.Join(' ', c.Subtypes ?? []),
                string.Join(' ', c.UnprovenKeywords ?? [])),
        };
    }

    /// <summary>The id sets a prompt highlights.</summary>
    private sealed record Marks(
        IReadOnlySet<Guid> Playable,
        IReadOnlySet<Guid> Selectable,
        IReadOnlySet<Guid> Attacking,
        IReadOnlyDictionary<Guid, IReadOnlyList<AbilityRefDto>> Abilities,
        bool HandSelectable,
        bool ManaSources = false)
    {
        public static readonly Marks None = new(new HashSet<Guid>(), new HashSet<Guid>(), new HashSet<Guid>(),
            new Dictionary<Guid, IReadOnlyList<AbilityRefDto>>(), false);

        public static Marks From(PromptModel? prompt) => prompt switch
        {
            PriorityPrompt p => None with
            {
                Playable = p.PlayableLandIds.Concat(p.CastableCardIds).Concat(p.Abilities.Select(a => a.PermanentInstanceId))
                    .Concat((p.TurnUpOptions ?? []).Select(o => o.PermanentInstanceId)).ToHashSet(),
                Abilities = p.Abilities.GroupBy(a => a.PermanentInstanceId)
                    .ToDictionary(g => g.Key, g => (IReadOnlyList<AbilityRefDto>)g.ToList()),
            },
            TargetsPrompt t => None with { Selectable = t.CandidateIds.ToHashSet() },
            // A creature that can attack or block is actionable (gold), not a target (cyan).
            AttackersPrompt a => None with { Playable = a.EligibleAttackerIds.ToHashSet() },
            // Only creatures with a legal block (engine #3702 BlockOptions) are actionable.
            BlockersPrompt b => None with { Playable = b.Blockers.ToHashSet(), Attacking = b.AttackerIds.ToHashSet() },
            ChoicePrompt c => None with { Selectable = c.Options.Where(o => o.Kind != "Value").Select(o => o.Id).ToHashSet() },
            DamageDivisionPrompt d => None with { Selectable = d.Targets.Select(t => t.TargetId).ToHashSet() },
            // CR 103.4 — the bottom prompt asks for cards from the viewer's own hand.
            BottomCardsPrompt => None with { HandSelectable = true },
            // With a choice of floating mana no permanent can be chosen: nothing is lit.
            PayManaPrompt m => None with { ManaSources = m.FloatingChoice is null && !m.FloatingPaysAll },
            _ => None,
        };
    }
}
