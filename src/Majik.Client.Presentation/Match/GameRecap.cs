using Majik.Client.Session;
using Majik.Core.Api.Dtos;

namespace Majik.Client.Presentation.Match;

/// <summary>One damage event to a player (CR 120): its source as the payload names it.</summary>
/// <param name="SourceName">The source card's name, or null when the payload gives none (never guessed).</param>
/// <param name="IsCombat">Combat damage (CR 510): "attacked for N".</param>
public sealed record Hit(string? SourceName, int Amount, bool IsCombat, Guid TargetPlayerId);

/// <summary>How a game ended, as far as the events and the final board say (CR 104.3).</summary>
public enum EndingKind
{
    /// <summary>A player's life reached 0 and the last change was damage (CR 704.5a).</summary>
    Damage,
    /// <summary>Life reached 0 by life loss that was not damage (paying life, "loses N life").</summary>
    LifeLoss,
    /// <summary>Ten or more poison counters (CR 704.5c).</summary>
    Poison,
    /// <summary>Drew from an empty library (CR 704.5b).</summary>
    Decked,
    /// <summary>21 or more combat damage from one commander (CR 903.10a, 704.6c).</summary>
    CommanderDamage,
    /// <summary>The viewer conceded (CR 104.3a).</summary>
    Conceded,
    /// <summary>A player lost and nothing above explains it (an effect such as "you lose the game").</summary>
    Other,
    /// <summary>A draw: the turn limit, both players at once, or the loop safety net.</summary>
    Draw,
    /// <summary>The engine faulted.</summary>
    Fault,
}

/// <summary>What the game-over screen says: the ending, its final blow (only from a damage event's
/// payload), and counts over the viewer's events.</summary>
/// <param name="FinalBlow">The last damage to the loser, when the ending is <see cref="EndingKind.Damage"/>.</param>
/// <param name="Line">One sentence on the ending ("Monastery Swiftspear attacked for 4.").</param>
/// <param name="DamageDealt">Damage to the other players (every source), from damage events.</param>
/// <param name="DamageTaken">Damage to the viewer.</param>
/// <param name="BiggestHit">The largest single damage event to another player.</param>
public sealed record GameRecap(EndingKind Ending, Hit? FinalBlow, string Line, int Turns, int DamageDealt, int DamageTaken,
    int SpellsCast, int CardsDrawn, Hit? BiggestHit)
{
    /// <summary>The face-down cards the engine showed to everyone at the end (CR 708.9), from the
    /// reveal events the viewer got: who owned each and what it was. Empty when none was face down.</summary>
    public IReadOnlyList<EndReveal> EndReveals { get; init; } = [];

    /// <summary>The game-over line for <see cref="EndReveals"/> ("Face-down cards turned up at the end:
    /// your Gurmag Angler, Bot's Grizzly Bears."); null when there are none. Names only what the engine sent.</summary>
    public string? EndRevealLine(MatchView final)
    {
        ArgumentNullException.ThrowIfNull(final);
        if (EndReveals.Count == 0) return null;
        var cards = EndReveals.Select(r =>
            (r.PlayerId == final.ViewerId ? "your " : $"{final.OtherName(r.PlayerId) ?? "a player"}'s ") + r.Name);
        return $"Face-down cards turned up at the end: {string.Join(", ", cards)}.";
    }
}

/// <summary>
/// Collects what the game-over screen needs from the viewer's event stream (display only; no
/// rules decisions): damage to each player, spells cast and cards drawn by the viewer, poison
/// counters on players, the last life change of each player. Fed by <see cref="MatchViewModel"/>.
/// </summary>
internal sealed class GameRecorder(Guid viewerId)
{
    private readonly Dictionary<Guid, Hit> _lastHit = new();
    private readonly Dictionary<Guid, bool> _lastLifeChangeWasDamage = new();
    private readonly Dictionary<Guid, int> _poison = new();
    private int _turns;
    private int _dealt, _taken, _spells, _drawn;
    private Hit? _biggest;
    // Damage to each player whose life loss has not come yet. All the damage of an event may be
    // announced before any of its life changes, which may be one for each hit or one for each
    // player (CR 510.2, 120.4).
    private readonly Dictionary<Guid, int> _awaitingLifeLoss = new();
    private Guid? _lastToLose;

    public void Add(EventDto e)
    {
        var p = e.Payload;
        if (e.Type.EndsWith("DamageDealtEvent", StringComparison.Ordinal))
        {
            if (!GameLog.Bool(p, "targetIsPlayer") || GameLog.Id(p, "targetInstanceId") is not Guid target) return;
            var amount = GameLog.Int(p, "amount") ?? 0;
            if (amount <= 0) return;
            var hit = new Hit(GameLog.Str(p, "sourceName") is { Length: > 0 } s ? s : null, amount,
                GameLog.Str(p, "damageType") == "Combat", target);
            _lastHit[target] = hit;
            _lastLifeChangeWasDamage[target] = true;
            // The life this damage takes is announced before play goes on (CR 120.3a).
            _awaitingLifeLoss[target] = _awaitingLifeLoss.GetValueOrDefault(target) + amount;
            if (target == viewerId) _taken += amount;
            else
            {
                _dealt += amount;
                if (_biggest == null || amount > _biggest.Amount) _biggest = hit;
            }
            return;
        }
        switch (e.Type)
        {
            case "LifeChangedEvent" when GameLog.Id(p, "playerId") is Guid player:
                // A gain (lifelink, CR 702.15b) leaves the player waiting.
                var lost = (GameLog.Int(p, "previous") ?? 0) - (GameLog.Int(p, "current") ?? 0);
                if (lost <= 0) break;
                var owed = _awaitingLifeLoss.GetValueOrDefault(player);
                _lastLifeChangeWasDamage[player] = owed > 0;
                if (owed > lost) _awaitingLifeLoss[player] = owed - lost;
                else _awaitingLifeLoss.Remove(player);
                break;
            case "LifePaidEvent" when GameLog.Id(p, "playerId") is Guid payer:
                _lastLifeChangeWasDamage[payer] = false;
                _awaitingLifeLoss.Remove(payer);
                break;
            case "SpellCastEvent" when GameLog.Id(p, "controllerId") == viewerId:
                _spells++;
                break;
            // Draws in the game, not the opening hand (CR 103.4: before the first turn).
            case "CardDrawnEvent" when GameLog.Id(p, "playerId") == viewerId && _turns >= 1:
                _drawn++;
                break;
            // CR 104.2a: the game ends when all but one player have lost; the last to lose ended it.
            case "PlayerLostEvent" when GameLog.Id(p, "playerId") is Guid gone:
                _lastToLose = gone;
                break;
            // Play goes on, so damage still waiting took no life (infect, CR 702.90b).
            case "PriorityReceivedEvent" or "StepStartedEvent":
                _awaitingLifeLoss.Clear();
                break;
            case "TurnStartedEvent" when GameLog.Int(p, "turn") is int turn:
                _awaitingLifeLoss.Clear();
                _turns = Math.Max(_turns, turn);
                break;
            case "CounterAddedEvent" when GameLog.Id(p, "targetInstanceId") is Guid on
                                          && string.Equals(GameLog.Str(p, "counterType"), "Poison", StringComparison.OrdinalIgnoreCase):
                _poison[on] = _poison.GetValueOrDefault(on) + (GameLog.Int(p, "amount") ?? 1);
                break;
        }
    }

    /// <summary>The recap for a game that ended with <paramref name="outcome"/>.</summary>
    /// <param name="final">The last view of the board.</param>
    /// <param name="youConceded">The viewer conceded (the client sent it).</param>
    /// <param name="safetyNet">The loop safety net ended the game (a draw that is an engine fault).</param>
    /// <param name="maxTurns">The game's turn limit.</param>
    public GameRecap Recap(MatchView final, GameOutcome outcome, bool youConceded, bool safetyNet, int maxTurns)
    {
        ArgumentNullException.ThrowIfNull(final);
        var turns = Math.Max(_turns, final.TurnNumber);
        GameRecap Make(EndingKind kind, string line, Hit? blow = null) =>
            new(kind, blow, line, turns, _dealt, _taken, _spells, _drawn, _biggest);

        switch (outcome)
        {
            case GameOutcome.Faulted:
                return Make(EndingKind.Fault, "The rules engine hit an error and the game could not continue.");
            case GameOutcome.Draw:
                return Make(EndingKind.Draw,
                    safetyNet ? "The game was stopped because it stopped making progress (an engine fault)."
                    : final.TurnNumber >= maxTurns ? $"The game reached the {maxTurns}-turn limit."
                    : final.Others.Count > 1 ? "The last players lost at the same time."
                    : "Both players lost at the same time.");
        }

        var youLost = outcome == GameOutcome.Lost;
        if (youLost && youConceded) return Make(EndingKind.Conceded, "You conceded.");
        // The player whose loss ended the game: the viewer, else the last other player to lose
        // (the events say who; a view with no such event names a player the state shows as lost).
        var others = final.Others;
        var loser = youLost ? final.You
            : others.FirstOrDefault(p => p.Id == _lastToLose) ?? others.FirstOrDefault(p => p.HasLost || p.Life <= 0)
              ?? others.FirstOrDefault() ?? PlayerView.Empty(Guid.Empty);
        // By name, whoever sits there: the bot ("Bot") or a person ("Sam").
        var who = youLost ? "You" : loser.ShortName;
        var whose = youLost ? "your" : "their";
        // Before life: the player loses to commander damage whatever their life total (CR 704.6c).
        if (CommanderLoss.Of(final, loser.Id) is { } by)
        {
            // The final blow is the commander itself; its last hit when the events saw it.
            var last = _lastHit.GetValueOrDefault(loser.Id);
            var blow = last?.SourceName == by.CommanderName ? last : new Hit(by.CommanderName, by.Damage, true, loser.Id);
            return Make(EndingKind.CommanderDamage,
                $"{who} took {by.Damage} commander damage from {by.CommanderName}: {final.LethalCommanderDamage} loses the game.", blow);
        }
        if (loser.Life <= 0)
        {
            if (_lastHit.TryGetValue(loser.Id, out var hit) && _lastLifeChangeWasDamage.GetValueOrDefault(loser.Id, true))
                return Make(EndingKind.Damage, BlowLine(hit), hit.SourceName != null ? hit : null);
            return Make(EndingKind.LifeLoss, $"{who} lost the last of {whose} life (life loss, not damage).");
        }
        if (_poison.GetValueOrDefault(loser.Id) >= 10)
            return Make(EndingKind.Poison, $"{who} got {whose} tenth poison counter.");
        if (loser.LibraryCount == 0)
            return Make(EndingKind.Decked, $"{who} had to draw from an empty library.");
        return Make(EndingKind.Other, $"{who} lost the game to an effect.");
    }

    private static string BlowLine(Hit hit) => hit switch
    {
        { SourceName: null } => $"The last {hit.Amount} damage came from an unknown source.",
        { IsCombat: true } => $"{hit.SourceName} attacked for {hit.Amount}.",
        _ => $"{hit.SourceName} dealt {hit.Amount} damage.",
    };
}
