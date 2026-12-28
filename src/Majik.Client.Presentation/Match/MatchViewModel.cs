using System.Collections.Concurrent;
using Majik.Client.Presentation.Cards;
using Majik.Client.Presentation.Prompts;
using Majik.Client.Session;
using Majik.Core.Api.Commands;
using Majik.Core.Api.Dtos;

namespace Majik.Client.Presentation.Match;

/// <summary>
/// The match screen's state, driven from one thread (the UI thread) by <see cref="Pump"/>.
/// <list type="bullet">
/// <item><b>Snapshot-authoritative.</b> Each pump that drains anything takes a fresh
///   <see cref="IGameSession.GetState"/> and replaces <see cref="View"/> wholesale. Events only
///   feed the <see cref="Log"/> and <see cref="LastEvents"/> (animation cues); they are never
///   folded into state.</item>
/// <item><b>Threading.</b> Construct it, call <see cref="Pump"/>, read its properties and call
///   <see cref="Submit"/> / <see cref="Concede"/> on one thread (the "owner"). <see cref="Changed"/>
///   is raised only on that thread. A submit result that completes on another thread is applied
///   at the next pump.</item>
/// <item><b>Never throws for game outcomes.</b> A refused command sets <see cref="LastRejection"/>
///   and keeps <see cref="CurrentPrompt"/>; a session exception is reported the same way.</item>
/// </list>
/// </summary>
public sealed class MatchViewModel
{
    private readonly IGameSession _session;
    private readonly int _ownerThread = Environment.CurrentManagedThreadId;
    private readonly ConcurrentQueue<Action> _deferred = new();
    private readonly GameLog _log;
    private readonly GameRecorder _recorder;
    private readonly Dictionary<Guid, string> _names = new();
    private readonly Dictionary<Guid, Guid> _turnedUp = new();
    private GameStateDto? _state;
    private long _lastSeq;

    public MatchViewModel(IGameSession session, ICardInfoService cards, TimeProvider? time = null)
    {
        _session = session ?? throw new ArgumentNullException(nameof(session));
        Cards = cards ?? throw new ArgumentNullException(nameof(cards));
        Reveals = new RevealNotices(time);
        View = MatchView.Empty(session.ViewerId);
        _log = new GameLog(session.ViewerId, NameOf, id => CommanderLoss.Of(View, id));
        _recorder = new GameRecorder(session.ViewerId);
    }

    /// <summary>The seat this screen shows.</summary>
    public Guid ViewerId => _session.ViewerId;

    /// <summary>Printed card text for the zoom view and text frames.</summary>
    public ICardInfoService Cards { get; }

    /// <summary>The board, replaced wholesale on every refresh.</summary>
    public MatchView View { get; private set; }

    /// <summary>The viewer's pending prompt, or null while the engine or another player is acting
    /// (and right after an accepted answer, until the next prompt arrives).</summary>
    public PromptModel? CurrentPrompt { get; private set; }

    /// <summary>Why the last command was refused; cleared by the next accepted command or new prompt.</summary>
    public string? LastRejection { get; private set; }

    /// <summary>Set once the game is over (won, lost, drawn or faulted).</summary>
    public EndedMessage? Ended { get; private set; }

    /// <summary>A command is in flight.</summary>
    public bool IsSubmitting { get; private set; }

    /// <summary>Every log line so far, oldest first (formatted by <see cref="GameLog"/>). Grows by
    /// appending; a later event may rewrite a recent line (a tap folded into its mana ability or
    /// attack becomes minor; chosen targets are appended to the cast line).</summary>
    public IReadOnlyList<LogEntry> Log => _log.Entries;

    /// <summary>Adds a line of the client's own to the log (a joined game's format, #219).</summary>
    public Guid? CardNameChooser { get; private set; }

    public void Note(string text) => _log.AddNote(_lastSeq, text);

    /// <summary>What the engine was last seen doing, from the events (e.g. "Resolving Lightning
    /// Bolt"); null when the latest events say nothing useful. See <see cref="EngineActivity"/>.</summary>
    public string? Activity { get; private set; }

    private readonly Resolution _resolution = new();

    /// <summary>#164: the reveals and looks shown to the viewer, each until acknowledged (never a timer).</summary>
    public RevealNotices Reveals { get; }

    /// <summary>The viewer acknowledged the notice shown (OK, Enter, Space or Esc). The engine is not told:
    /// no prompt waits on it.</summary>
    public void AcknowledgeReveal()
    {
        if (Reveals.Current == null) return;
        Reveals.Acknowledge();
        ApplyOnOwner(() => { });
    }

    /// <summary>The look that is not a notice of its own because <see cref="CurrentPrompt"/> shows all its
    /// cards, else null: the question says it is a look.</summary>
    public RevealNotice? FoldedLook { get; private set; }

    /// <summary>#115: the spell or ability resolving now (CR 608.2), followed through the events; null
    /// when nothing is (a land's "pay 2 life?" at priority, a cleanup discard). A choice asked now is
    /// part of its resolution and can no longer take the activation or cast back.</summary>
    public ResolvingObject? Resolving => _resolution.Current;

    /// <summary>The engine's loop safety net ended the game as a draw (its message), else null.
    /// The session reports such a game as <see cref="GameOutcome.Draw"/> (both players lose at
    /// once, no winner, CR 104.4a); this tells it apart from an ordinary draw.</summary>
    public string? SafetyNetMessage { get; private set; }

    /// <summary>Events drained by the most recent pump that changed something (animation cues).</summary>
    public IReadOnlyList<EventDto> LastEvents { get; private set; } = [];

    private readonly CardMotionCues _cardCues = new();

    private IReadOnlyList<CardMotionCue> _pendingCues = [];

    /// <summary>A replay re-establishes the live baseline and invalidates visual and audio tails.</summary>
    public long CueBaseline { get; private set; }

    /// <summary>Take this board update's beats once, even if the scene is recreated.</summary>
    public IReadOnlyList<CardMotionCue> TakeCardCues()
    {
        var cues = _pendingCues;
        _pendingCues = [];
        return cues;
    }

    /// <summary>Raised on the owner thread, at most once per <see cref="Pump"/> (and once when a
    /// submit result is applied on the owner thread), whenever any property may have changed.</summary>
    public event Action? Changed;

    /// <summary>A command is being sent (raised on the calling thread, before the session answers):
    /// lets a debug driver see that a click on screen produced an answer.</summary>
    public event Action<GameCommand>? Submitted;

    /// <summary>Drain the session, re-snapshot, and raise <see cref="Changed"/> once if anything
    /// moved. Cheap when nothing is queued: call it every frame.</summary>
    public void Pump()
    {
        var changed = false;
        while (_deferred.TryDequeue(out var apply))
        {
            apply();
            changed = true;
        }

        List<EventDto>? events = null;
        var prompted = false;
        long replayThrough = 0;
        while (_session.TryDequeue(out var message))
        {
            changed = true;
            switch (message)
            {
                case PromptMessage { Prompt: var prompt } when prompt.PlayerId == ViewerId:
                    CurrentPrompt = PromptClassifier.Classify(prompt);
                    FoldedLook = null;
                    LastRejection = null;
                    prompted = true;
                    if (CurrentPrompt is UnknownPrompt or { IsEmptyRequired: true }) LogDefect(CurrentPrompt);
                    break;
                case EventMessage { Event: var e, IsReplay: var replay }:
                    if (RevealNotices.InvalidEndReveal(e)) break;
                    (events ??= new()).Add(e);
                    _lastSeq = Math.Max(_lastSeq, e.Seq);
                    if (replay) replayThrough = Math.Max(replayThrough, e.Seq);
                    break;
                case AwaitingCardNameMessage { PlayerId: var chooser }:
                    CardNameChooser = chooser;
                    break;
                case EndedMessage ended:
                    CardNameChooser = null;
                    Ended = ended;
                    CurrentPrompt = null;
                    break;
            }
        }

        var before = View;
        // Snapshot first, so log lines can name cards that just entered.
        if (changed || _state == null) changed |= Refresh();
        var turnedUp = false;
        if (events != null)
        {
            foreach (var e in events)
            {
                GameLog.Learn(e, _names);
                // CR 708.8: both ids of a turned-up permanent are public from now on.
                if (e.Type == "PermanentTurnedFaceUp" && GameLog.Id(e.Payload, "faceDownId") is Guid alias
                    && GameLog.Id(e.Payload, "cardId") is Guid now && alias != now)
                {
                    _turnedUp[alias] = now;
                    turnedUp = true;
                }
                // CR 708.8: the card's own controller may have known this very id as a face-down
                // permanent, so the name remembered for it is out of date: the face-up one, or none yet.
                if (e.Type == "PermanentTurnedFaceUp" && GameLog.Id(e.Payload, "cardId") is Guid up)
                {
                    if (FaceUpName(up) is { } name) _names[up] = name;
                    else _names.Remove(up);
                }
                _log.Add(e, e.Type is PhasingEvents.Out or PhasingEvents.In ? PhasingEvents.LogLine(e, before, View) : null);
                _recorder.Add(e);
                if (e.Type == "LoopSafetyNetTrippedEvent")
                    SafetyNetMessage = GameLog.Str(e.Payload, "message") is { Length: > 0 } m ? m : "The game stopped making progress.";
                Activity = EngineActivity.After(e, Activity, NameOf);
                _resolution.See(e);
                Reveals.Add(e, ViewerId);
            }
            if (replayThrough > 0)
            {
                CueBaseline++;
                _cardCues.AdvanceTo(replayThrough);
                events.RemoveAll(e => e.Seq <= replayThrough);
            }
        }
        if (changed && _state != null) _log.NoteChosenNames(_state, _lastSeq);
        changed |= DecideLooks(prompted, events);
        // The snapshot was read before these events: the view learns the new pair now, not at the next refresh.
        if (turnedUp) Rebuild();
        changed |= _log.ExplainLosses();
        // The snapshot is exact at a prompt (and may lag the events between prompts).
        if (prompted) _resolution.Sync(View.Stack);
        // A change with no events (a prompt alone) must not leave the last batch to be cued again.
        if (changed)
        {
            _pendingCues = _cardCues.Consume(events ?? [], ViewerId, CurrentPrompt, Ended?.Outcome, out var fresh);
            LastEvents = fresh;
            Changed?.Invoke();
        }
    }

    // The viewer's prompt decides the looks before it, whichever arrived first; a prompt already being
    // answered is not the question of a new look. With no question, a held look comes up after a short wait.
    private bool DecideLooks(bool prompted, List<EventDto>? events)
    {
        var looked = events?.Any(e => e.Type == "CardRevealedEvent") == true;
        if (Ended != null) return Reveals.Release() | Decide(null);
        if (CurrentPrompt != null && (prompted || (looked && !IsSubmitting))) return Decide(CurrentPrompt);
        return Reveals.Release();
    }

    private bool Decide(PromptModel? question)
    {
        var version = Reveals.Version;
        var count = Reveals.Count;
        FoldedLook = Reveals.Ask(question) ?? FoldedLook;
        return Reveals.Version != version || Reveals.Count != count;
    }

    /// <summary>Submit a command (build it with <see cref="Intents"/>). Accepted: the answered
    /// prompt is cleared and the next one arrives through <see cref="Pump"/>. Refused:
    /// <see cref="LastRejection"/> is set and the prompt stays. Never throws.</summary>
    public async Task Submit(GameCommand command, PromptModel? expectedPrompt = null)
    {
        ArgumentNullException.ThrowIfNull(command);
        if (expectedPrompt != null && (IsSubmitting || !ReferenceEquals(CurrentPrompt, expectedPrompt))) return;
        var answering = CurrentPrompt;
        IsSubmitting = true;
        // Answered before the screen took the cues: the client did it itself (auto-pass, F6,
        // automatic payment), so the prompt was never shown and asks for no attention.
        var unseen = _pendingCues.Any(cue => cue.Kind == CardMotionKind.Attention);
        if (unseen) _pendingCues = _pendingCues.Where(cue => cue.Kind != CardMotionKind.Attention).ToArray();
        Submitted?.Invoke(command);
        SubmitResult result;
        try
        {
            result = await _session.SubmitAsync(command).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            result = SubmitResult.Rejected($"The command could not be sent: {ex.Message}");
        }

        ApplyOnOwner(() =>
        {
            IsSubmitting = false;
            if (result.Accepted)
            {
                LastRejection = null;
                if (ReferenceEquals(CurrentPrompt, answering))
                {
                    CurrentPrompt = null;
                    _cardCues.Answered(rearm: unseen || command is PassPriorityCommand);
                }
                Rebuild();
            }
            else if (ReferenceEquals(CurrentPrompt, answering))
            {
                LastRejection = result.RejectionReason ?? "The engine refused the command.";
            }
        });
    }

    /// <summary>The viewer conceded (this view model sent it).</summary>
    public bool YouConceded { get; private set; }

    /// <summary>The game-over recap from the events seen so far and the board (see
    /// <see cref="GameRecap"/>); null until <see cref="Ended"/>.</summary>
    /// <param name="maxTurns">The game's turn limit (tells a turn-limit draw apart).</param>
    public GameRecap? Recap(int maxTurns) => Ended is { } ended ? Recap(ended, View, maxTurns) : null;

    /// <summary>The recap for <paramref name="ended"/> over the events seen so far, read against
    /// <paramref name="final"/> (the board the game-over screen reports).</summary>
    public GameRecap Recap(EndedMessage ended, MatchView final, int maxTurns)
    {
        ArgumentNullException.ThrowIfNull(ended);
        return _recorder.Recap(final, ended.Outcome, YouConceded, SafetyNetMessage != null, maxTurns)
            with { EndReveals = Reveals.EndReveals.ToList() };
    }

    /// <summary>Concede (CR 104.3a). The end arrives as <see cref="Ended"/> through <see cref="Pump"/>. Never throws.</summary>
    public async Task Concede()
    {
        if (Environment.CurrentManagedThreadId == _ownerThread) YouConceded = true;
        else ApplyOnOwner(() => YouConceded = true);
        try
        {
            await _session.ConcedeAsync().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            ApplyOnOwner(() => LastRejection = $"Concede failed: {ex.Message}");
        }
    }

    private void ApplyOnOwner(Action apply)
    {
        if (Environment.CurrentManagedThreadId == _ownerThread)
        {
            apply();
            Changed?.Invoke();
        }
        else
        {
            _deferred.Enqueue(apply);
        }
    }

    /// <summary>Re-read the snapshot. False when the session has none (yet, or any more).</summary>
    private bool Refresh()
    {
        var state = _session.GetState();
        if (state == null) return false;
        _state = state;
        foreach (var p in state.Players)
        {
            _names[p.Id] = PlayerView.Short(p.Name);
            foreach (var zone in new[] { p.Hand, p.Battlefield, p.Graveyard, p.Exile, p.Command })
                foreach (var c in zone?.Cards ?? [])
                    if (c.InstanceId != Guid.Empty)
                    {
                        _names[c.InstanceId] = c.Name;
                        if (_turnedUp.Count != 0) _log.NameTurnUp(c);
                    }
        }
        foreach (var s in state.Stack) _names[s.Id] = s.Description;
        Rebuild();
        return true;
    }

    private void Rebuild()
    {
        if (_state != null)
            View = MatchViewBuilder.Build(_state, ViewerId, CurrentPrompt) with { TurnedUp = _turnedUp.Count == 0 ? View.TurnedUp : new Dictionary<Guid, Guid>(_turnedUp) };
    }

    private string? NameOf(Guid id) => _names.TryGetValue(id, out var n) ? n : null;

    // The name of the card with this id where the snapshot shows it face up, in any zone.
    private string? FaceUpName(Guid id) => _state?.Players
        .SelectMany(p => new[] { p.Battlefield, p.Graveyard, p.Exile, p.Hand, p.Command })
        .SelectMany(zone => zone?.Cards ?? [])
        .FirstOrDefault(c => c.InstanceId == id && !c.IsFaceDown)?.Name;

    // Review focus 1: an unknown or empty-required prompt is shown, concedable, and logged.
    private void LogDefect(PromptModel prompt)
    {
        var why = prompt is UnknownPrompt u ? u.Reason : "a required pick with nothing offered";
        _log.AddDefect(_lastSeq,
            $"Engine prompt defect ({why}); expected [{string.Join(", ", prompt.Raw.ExpectedKinds)}]. You can concede.");
    }
}
