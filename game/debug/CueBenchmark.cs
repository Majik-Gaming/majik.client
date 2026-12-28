using System.Diagnostics;
using System.Text.Json;
using Godot;
using Majik.Client.Game.Autoload;
using Majik.Client.Game.Scenes;
using Majik.Client.Game.Table;
using Majik.Client.Game.Ui;
using Majik.Client.Presentation.Match;
using Majik.Client.Presentation.Prompts;
using Majik.Client.Session;
using Majik.Client.Ui.Board;
using Majik.Core.Api.Commands;
using Majik.Core.Api.Dtos;

namespace Majik.Client.Game.Debug;

/// <summary>Run with the hidden launcher, Dummy audio and --cue-benchmark=on|off.
/// A placed table goes through the real match pump, renderer and input path.</summary>
public partial class CueBenchmark(bool effects) : Node
{
    private readonly Guid _game = Guid.NewGuid();
    private readonly Guid[] _seats = Enumerable.Range(0, 4).Select(_ => Guid.NewGuid()).ToArray();
    private readonly List<double> _frames = [], _cueCpu = [];
    private readonly List<GameCommand> _commands = [];
    private long _sequence, _previousFrame;
    private bool _measuring;
    private int _peakSlots, _inputs;
    private Match? _match;
    private SessionHost Host => SessionHost.Instance;

    public override async void _Ready()
    {
        try
        {
            CardImages.TextOnly = true;
            CardNode.FreezeCues = false;
            Host.Settings.DownloadImages = false;
            Host.Settings.ReduceMotion = !effects;
            Host.Settings.FullControl = true;
            // Pace the real renderer at 60 Hz independently of the hidden desktop's swap interval.
            DisplayServer.WindowSetVsyncMode(DisplayServer.VSyncMode.Disabled);
            Engine.MaxFps = 60;

            var (state, wipe) = Table();
            var me = _seats[0];
            var session = new PlacedSession(me, _commands);
            var priority = new PromptDto(_game, me, [nameof(PassPriorityCommand)],
                LegalActions: new([], [], []));
            var choice = new PromptDto(_game, me, [nameof(ChooseYesNoCommand)],
                YesNoView: new("Keep this choice?"));
            var attackers = state.Players.Single(it => it.Id == me).Battlefield.Cards.Take(12).Select(c => new { attackerId = c.InstanceId }).ToArray();
            object attack = new { attackingPlayerId = me, attackers };
            var moves = state.Players.SelectMany(seat => seat.Battlefield.Cards.Select(card => (object)new
            {
                cardId = card.InstanceId, ownerId = seat.Id, from = "Battlefield", to = "Graveyard",
            })).ToArray();

            await Frames(2);
            VerifySettings();
            await VerifySettingsKeyboard();
            session.Show(state, priority);
            Host.Attach(session, new LocalGameOptions("Seat 1", BuiltInDecks.CommanderNames[0], BuiltInDecks.CommanderNames[1], 1)
                { Format = MatchFormat.Commander });

            await Frames(50);
            var match = _match = GetTree().CurrentScene as Match ?? throw new InvalidOperationException("Match did not open.");
            Require(GetTree().Root.Size == new Vector2I(1920, 1080), "The benchmark requires 1920x1080.");

            if (Host.Args.Has("board-update-check"))
            {
                await VerifyBoardUpdates(match, session, state, wipe, priority, choice, attack, moves);
                // That check closed its match; the local cues get a fresh one.
                var next = new PlacedSession(me, _commands);
                next.Show(state, priority);
                Host.Attach(next, new LocalGameOptions("Seat 1", BuiltInDecks.CommanderNames[0], BuiltInDecks.CommanderNames[1], 1)
                    { Format = MatchFormat.Commander });
                await Frames(50);
                match = _match = GetTree().CurrentScene as Match ?? throw new InvalidOperationException("Match did not reopen.");
                await VerifyTurnAndPromptRings(match, next, state, priority, choice);
                await VerifyResultKeyboard(match);
                Host.Quit(0);
                return;
            }

            if (effects)
            {
                // Exercise replacement while the real tween is still active even if frame pacing varies.
                Engine.TimeScale = 0.01;
                // A real painted attack is invalidated before a different cue leases the freed slot.
                var first = state.Players.Single(it => it.Id == me).Battlefield.Cards[0];
                session.Show(state, priority, Event("AttackersDeclaredEvent", new { attackingPlayerId = me, attackers = attackers.Take(1) }));
                await Frames(2);
                Require(match.ActiveCueSlots == 1 && match.PaintedCueSlots == 1, "The visible attacker did not paint its overlay.");
                var masked = first with { Name = "(face down)", IsFaceDown = true };
                var seat = state.Players.Single(it => it.Id == me) with { Battlefield = new([masked, .. state.Players.Single(it => it.Id == me).Battlefield.Cards.Skip(1)]) };
                session.Show(state with { Players = [seat, .. state.Players.Where(it => it.Id != me)] }, priority,
                    Event("LibraryShuffledEvent", new { playerId = me }));
                await Frames(2);
                Require(match.ActiveCueSlots == 1 && match.PaintedCueSlots == 0,
                    $"The shuffle should replace the old painted attack (active {match.ActiveCueSlots}, painted {match.PaintedCueSlots}).");
                var window = GetTree().Root;
                window.EmitSignal(Window.SignalName.FocusExited);
                Require(match.ActiveCueSlots == 0, "Focus loss did not clear the pool immediately.");
                session.Show(state, priority, Event("LibraryShuffledEvent", new { playerId = me }));
                await Frames(2);
                Require(match.ActiveCueSlots == 0, "An unfocused match drew a cue.");
                window.EmitSignal(Window.SignalName.FocusEntered);
                await Frames(2);
                Require(match.ActiveCueSlots == 0, "Focus return replayed an obsolete cue.");
                session.Show(state, priority, Event("LibraryShuffledEvent", new { playerId = me }));
                await Frames(2);
                Require(match.ActiveCueSlots == 1, "The next live cue did not render.");
                window.Size = new Vector2I(1440, 900);
                await Frames(3);
                Require(match.ActiveCueSlots == 0, "A resize left a cue at its old position.");
                window.Size = new Vector2I(1920, 1080);
                await Frames(3);
                session.Show(state, priority, Event("LibraryShuffledEvent", new { playerId = me }));
                await Frames(2);
                Require(match.ActiveCueSlots == 1, "The pool did not accept a cue after resize.");
                Host.Settings.ReduceMotion = true;
                Require(match.ActiveCueSlots == 0, "Reduce Motion did not clear the pool immediately.");
                Host.Settings.ReduceMotion = false;
                session.Show(state, priority, Event("AttackersDeclaredEvent", attack));
                await Frames(2);
                Require(match.ActiveCueSlots == 1, "A group lunge did not start.");
                session.Show(wipe, choice); // a projected board change without a mapped departure
                await Frames(2);
                // The one slot left is the ring on the new choice, which needs the player (#291).
                Require(match.ActiveCueSlots == 1 && match.PromptAccentShown, "A seat kept its lunge after its attackers left.");
                var discard = first with { InstanceId = Guid.NewGuid(), Zone = "Hand" };
                var tucked = discard with { InstanceId = Guid.NewGuid() };
                var withHand = state.Players.Single(it => it.Id == me) with { Hand = new([discard, tucked]) };
                var trigger = new StackObjectDto(Guid.NewGuid(), "TriggeredAbility", me, "Permanent trigger") { SourceCardId = first.InstanceId };
                var exiledCard = discard with { InstanceId = Guid.NewGuid(), Zone = "Exile" };
                var spell = new StackObjectDto(Guid.NewGuid(), "Spell", me, exiledCard.Name) { SourceCardId = exiledCard.InstanceId };
                session.Show(state with { Players = [withHand, .. state.Players.Where(it => it.Id != me)], Stack = [trigger, spell] }, priority);
                await Frames(3);
                var handNode = match.Board.NodeOf(discard.InstanceId);
                var tuckedNode = match.Board.NodeOf(tucked.InstanceId);
                var triggerNode = match.Board.NodeOf(trigger.Id);
                var spellNode = match.Board.NodeOf(spell.Id);
                Require(handNode != null && tuckedNode != null && triggerNode != null && spellNode != null,
                    "The departure fixtures did not appear on the board.");
                var grave = wipe.Players.Single(it => it.Id == me).Graveyard.Cards.Append(discard with { Zone = "Graveyard" }).ToArray();
                var discarded = wipe.Players.Single(it => it.Id == me) with { Graveyard = new(grave), Exile = new([exiledCard]) };
                session.Show(wipe with { Players = [discarded, .. wipe.Players.Where(it => it.Id != me)] }, choice, moves.Select(move => Event("CardMovedEvent", move))
                    .Append(Event("CardMovedEvent", new { cardId = exiledCard.InstanceId, ownerId = me, from = "Stack", to = "Exile" }))
                    .Append(Event("CardMovedEvent", new { cardId = discard.InstanceId, ownerId = me, from = "Hand", to = "Graveyard" }))
                    .Append(Event("CardMovedEvent", new { ownerId = me, hidden = true, from = "Hand", to = "Library" })).ToArray());
                await Frames(2);
                Require(IsInstanceValid(handNode) && handNode!.Leaving, "The wipe swallowed a separate hand departure.");
                Require(IsInstanceValid(triggerNode) && triggerNode!.Leaving, "Losing a source swallowed its separate stack ability.");
                Require(!IsInstanceValid(spellNode) || !spellNode!.IsVisibleInTree(), "The exiled spell flew twice.");
                Require(!IsInstanceValid(tuckedNode) || !tuckedNode!.IsVisibleInTree(), "A card tucked into a hidden zone kept its face.");
                Engine.TimeScale = 1;
            }

            match.CueMeasurement = (milliseconds, hasCue) => { if (_measuring && hasCue) _cueCpu.Add(milliseconds); };
            for (var burst = 0; burst < 29; burst++)
            {
                // Warm the same paths (including the first large reflow) before sampling.
                if (burst == 3) _inputs = 0;
                _measuring = false;
                session.Show(state, priority);
                // Rebuild the fixture outside the sample, then measure the settled table through
                // both updates and the ensuing effects at wall-clock speed.
                await Frames(24);
                _measuring = burst >= 3;
                _previousFrame = 0;
                await Frames(6);
                session.Show(state, priority with { }, Event("AttackersDeclaredEvent", attack));
                await Frames(2);
                Require(match.ActiveCueSlots == (effects ? 1 : 0), "Twelve attackers should make one group stroke in Full motion.");

                // Move the next action through the first, middle and last part of the lunge.
                await Frames((burst % 3) switch { 0 => 0, 1 => 4, _ => 10 });
                var answered = _commands.Count;
                UiInput.Key(Key.Space);
                await Frames(1);
                Require(_commands.Count == answered + 1 && _commands[^1] is PassPriorityCommand, "Priority input waited for an effect.");
                _inputs++;

                session.Show(wipe, choice with { }, moves.Select(move => Event("CardMovedEvent", move)).ToArray());
                await Frames(2);
                // Four departures, and the ring on the choice that arrives with them (#291).
                Require(match.ActiveCueSlots == (effects ? 5 : 0) && match.PromptAccentShown == effects,
                    "The wipe should replace the lunge with one departure per seat.");
                Require(match.Vm.CurrentPrompt is YesNoPrompt, "The new choice did not appear with the wipe.");
                answered = _commands.Count;
                UiInput.Key(Key.Enter);
                await Frames(1);
                Require(_commands.Count == answered + 1 && _commands[^1] is ChooseYesNoCommand, "The new choice waited for its overlays.");
                _inputs++;
                await Frames(15);
            }

            _measuring = false;
            await Frames(30);
            var settled = new List<double>();
            var previous = Stopwatch.GetTimestamp();
            for (var i = 0; i < 120; i++)
            {
                await Frames(1);
                var now = Stopwatch.GetTimestamp();
                settled.Add(Stopwatch.GetElapsedTime(previous, now).TotalMilliseconds);
                previous = now;
            }

#if DEBUG
            const string build = "debug";
#else
            const string build = "release";
#endif
            GD.Print(FormattableString.Invariant($"[cue-benchmark] build={build} effects={(effects ? "on" : "off")} frames={_frames.Count} frame_p50_ms={Percentile(_frames, 0.5):F3} frame_p95_ms={Percentile(_frames, 0.95):F3} frame_p99_ms={Percentile(_frames, 0.99):F3} frame_max_ms={_frames.Max():F3} settled_wipe_p95_ms={Percentile(settled, 0.95):F3} cue_batches={_cueCpu.Count} cue_cpu_p95_ms={Percentile(_cueCpu, 0.95):F3} peak_slots={_peakSlots} actions={_inputs}"));
            if (effects)
            {
                Engine.TimeScale = 0.01;
                session.Show(wipe, choice, Event("LibraryShuffledEvent", new { playerId = me }));
                await Frames(2);
                Require(match.ActiveCueSlots == 1, "The scene exit fixture had no live cue.");
                Host.GoTo(Screens.MainMenu);
                await Frames(4);
                Require(!IsInstanceValid(match), "Leaving the match retained its overlay owner.");
                Engine.TimeScale = 1;
            }
            Host.Quit(0);
        }
        catch (Exception error)
        {
            GD.PushError($"[cue-benchmark] {error}");
            Host.Quit(1);
        }
    }

    // Run with --board-update-check and --cue-benchmark=on or =off. Limits count
    // work on the real scene and renderer, independently of this machine's speed.
    /// <summary>#291: the ring on my turn line is not the prompt's, so the next prompt (an
    /// automatic pass brings one at once) leaves it to finish.</summary>
    private async Task VerifyTurnAndPromptRings(Match match, PlacedSession session, GameStateDto state,
        PromptDto priority, PromptDto choice)
    {
        // Control passes away, so the next choice asks for attention again.
        session.Show(state, priority with { }, Event("PriorityReceivedEvent", new { playerId = _seats[1] }));
        await Frames(60);
        Require(match.ActiveCueSlots == 0, "A cue outlived its tween.");
        Engine.TimeScale = 0.01;
        session.Show(state, priority with { }, Event("TurnStartedEvent", new { playerId = _seats[0], turn = 2 }));
        await Frames(2);
        Require(match.ActiveCueSlots == (effects ? 1 : 0), $"My turn did not ring (active {match.ActiveCueSlots}, attention {match.PromptAccentShown}).");
        session.Show(state, choice with { });
        await Frames(2);
        Require(match.ActiveCueSlots == (effects ? 2 : 0) && match.PromptAccentShown == effects,
            $"The next prompt cut off the turn ring (active {match.ActiveCueSlots}).");
        Engine.TimeScale = 1;
        GD.Print("[board-update-check] turn and prompt rings ok");
    }

    /// <summary>#291: the result and the log over it keep the keyboard; nothing behind takes it.
    /// Ends the match, so it runs last.</summary>
    private async Task VerifyResultKeyboard(Match match)
    {
        match.OpenResult(new MatchResult(new EndedMessage(GameOutcome.Lost, _seats[1], null), match.Vm.View, [],
            Host.Options!, null, null));
        await Frames(3);
        var result = match.Result!;
        bool FocusIn(Control part) => GetViewport().GuiGetFocusOwner() is { } owner && part.IsAncestorOf(owner);
        Require(FocusIn(result), "The result opened without keyboard focus.");
        result.FindChildren("*", nameof(Button), true, false).OfType<Button>()
            .Single(button => button.Text == "Review the game log").GrabFocus();
        UiInput.Key(Key.Enter);
        await Frames(20);
        var log = result.GetChildren().OfType<LogModal>().Single();
        for (var press = 0; press < 6; press++)
        {
            UiInput.Key(Key.Tab, shift: press >= 3);
            await Frames(2);
            Require(FocusIn(log), $"Tab left the log for what is behind it (press {press + 1}).");
        }
        UiInput.Key(Key.Escape);
        await Frames(20);
        UiInput.Key(Key.Tab);
        await Frames(2);
        Require(FocusIn(result), "Closing the log left the keyboard nowhere.");
        GD.Print("[board-update-check] result keyboard ok");
    }

    private async Task VerifyBoardUpdates(Match match, PlacedSession session, GameStateDto state, GameStateDto wipe,
        PromptDto priority, PromptDto choice, object attack, object[] moves)
    {
        var player = state.Players.Single(seat => seat.Id == _seats[0]);
        var first = player.Battlefield.Cards[0];
        var played = first with { InstanceId = Guid.NewGuid(), Name = "Played permanent", Types = ["Land"], Power = null, Toughness = null };
        GameStateDto Change(IEnumerable<CardSnapshotDto> cards) => state with
        {
            Players = [player with { Battlefield = new(cards.ToArray()) }, .. state.Players.Skip(1)],
        };
        var originals = player.Battlefield.Cards.ToDictionary(card => card.InstanceId,
            card => match.Board.NodeOf(card.InstanceId) ?? throw new InvalidOperationException("Missing benchmark permanent."));

        async Task Verify(string update, GameStateDto next, PromptDto prompt, Action firstFrame,
            (int Nodes, int Layouts, int Bakes) limit, params EventDto[] events)
            => await VerifyFrom(state, update, next, prompt, firstFrame, limit, events);

        async Task VerifyFrom(GameStateDto from, string update, GameStateDto next, PromptDto prompt, Action firstFrame,
            (int Nodes, int Layouts, int Bakes) limit, params EventDto[] events)
        {
            session.Show(from, priority);
            await Frames(32);
            var before = (CardNode.Created, Layouts: BoardView.Layouts + ZonePile.Layouts, CardNode.Bakes);
            session.Show(next, prompt, events);
            for (var frame = 0; frame < 16; frame++)
            {
                var bakes = CardNode.Bakes;
                await Frames(1);
                Require(CardNode.Bakes - bakes <= 4, $"{update} exceeded the shared per-frame capture budget.");
                if (frame == 0) firstFrame();
            }
            var work = (Nodes: CardNode.Created - before.Created, Layouts: BoardView.Layouts + ZonePile.Layouts - before.Layouts,
                Bakes: CardNode.Bakes - before.Bakes);
            Require(work.Nodes <= limit.Nodes && work.Layouts <= limit.Layouts && work.Bakes <= limit.Bakes,
                $"{update} did {work} (nodes, layouts, bakes), limit {limit}.");
            GD.Print($"[board-update-check] {update} nodes={work.Nodes} layouts={work.Layouts} bakes={work.Bakes}");
        }

        void Tapped(int count)
        {
            foreach (var (card, i) in player.Battlefield.Cards.Select((card, i) => (card, i)))
            {
                var node = match.Board.NodeOf(card.InstanceId);
                Require(ReferenceEquals(node, originals[card.InstanceId]) && node?.Card?.Tapped == (i < count)
                    && node.Target is { } target && (target.RotationDegrees != 0) == (i < count),
                    $"Permanent {i + 1} lost its node or has the wrong tap placement on the first frame.");
            }
        }

        await Verify("unchanged", state, priority, () => Tapped(0), (0, 0, 0));
        await Verify("attack", Change(player.Battlefield.Cards.Select((card, i) => card with { Tapped = i < 12 })),
            priority, () => Tapped(12), (0, 2, 12), Event("AttackersDeclaredEvent", attack));
        await Verify("tap", Change(player.Battlefield.Cards.Select((card, i) => card with { Tapped = i == 0 })),
            priority, () => Tapped(1), (0, 2, 1));
        await Verify("play", Change(player.Battlefield.Cards.Append(played)), priority, () =>
        {
            var node = match.Board.NodeOf(played.InstanceId);
            Require(node is { Target: not null, MouseFilter: Control.MouseFilterEnum.Stop }
                && node.Face.Name == played.Name && node.IsVisibleInTree(), "A played card had no face or hit area on the first frame.");
            Tapped(0);
        }, (1, 3, 1));

        // CR 702.26: every permanent at the table goes in one group, fading where it stands, and comes back.
        var away = state with
        {
            Players = state.Players.Select(seat => seat with
            {
                Battlefield = new([]),
                PhasedOut = seat.Battlefield.Cards.Select(card =>
                    new PhasedPermanentDto(card.InstanceId, card.Name, false, seat.Id, false)).ToArray(),
            }).ToArray(),
        };
        var everyone = new { permanentIds = state.Players.SelectMany(seat => seat.Battlefield.Cards).Select(card => card.InstanceId).ToArray() };
        Require(everyone.permanentIds.Length >= 30, "The phasing fixture has fewer than thirty permanents.");
        await Verify("phase-out", away, priority, () =>
        {
            Require(originals.Values.All(node => !IsInstanceValid(node) || (node.Leaving
                    && node.MouseFilter == Control.MouseFilterEnum.Ignore && node.FocusMode == Control.FocusModeEnum.None))
                && match.Board.LiveNodes.All(node => node.Zone != BoardZone.Battlefield),
                "A phased-out permanent stayed on the live board.");
        }, (0, 4, 0), Event(PhasingEvents.Out, everyone));
        await VerifyFrom(away, "phase-in", state, priority, () =>
        {
            Require(originals.Keys.All(id => match.Board.NodeOf(id) is { Target: not null }), "A permanent did not return in place.");
        }, (50, 4, 50), Event(PhasingEvents.In, everyone));
        session.Show(state, priority);
        await Frames(16);
        originals = player.Battlefield.Cards.ToDictionary(card => card.InstanceId, card => match.Board.NodeOf(card.InstanceId)!);

        var masked = first with { Name = "(face down)", IsFaceDown = true };
        await Verify("conceal", Change([masked, .. player.Battlefield.Cards.Skip(1)]), priority, () =>
        {
            var node = match.Board.NodeOf(first.InstanceId);
            Require(ReferenceEquals(node, originals[first.InstanceId]) && node is { HasBakedFace: false, Face: { IsHidden: true, Name: "" } },
                "Concealing a card left its old face visible.");
        }, (0, 2, 1));

        // Change the face twice while the first revision is behind the capture budget.
        var changed = player.Battlefield.Cards.Select(card => card with { Name = "Changed " + card.Name }).ToArray();
        session.Show(Change(changed), priority);
        await Frames(1);
        var queued = changed.Last();
        var held = match.Board.NodeOf(queued.InstanceId)!;
        Require(held.Face.Name == queued.Name && !held.HasBakedFace, "A transformed card retained the old texture.");
        match.DebugHover(queued.InstanceId);
        session.Show(Change(changed.Select(card => card.InstanceId == queued.InstanceId
            ? card with { IsFaceDown = true, Name = "(face down)" } : card)), priority);
        await Frames(1);
        Require(ReferenceEquals(match.Board.NodeOf(queued.InstanceId), held) && held.Face.IsHidden
            && !held.HasBakedFace && match.PreviewName != queued.Name, "The queued revision survived concealment.");
        await Frames(16);
        Require(held.HasBakedFace && held.Face.IsHidden && match.PreviewName != queued.Name,
            "The concealed card did not finish with its current back.");
        match.DebugHover(Guid.Empty);

        var shown = state.Players.Single(seat => seat.Id == match.Shown.Id);
        var taken = changed[0];
        var other = shown with { Battlefield = new([taken, .. shown.Battlefield.Cards]) };
        var transferred = Change(changed.Skip(1));
        session.Show(transferred with { Players = transferred.Players.Select(seat => seat.Id == other.Id ? other : seat).ToArray() }, priority);
        await Frames(1);
        var moved = match.Board.NodeOf(taken.InstanceId);
        Require(ReferenceEquals(moved, originals[taken.InstanceId]) && moved!.Face.Name == taken.Name,
            "Changing control lost the physical card.");
        match.ShowPlayer(_seats.First(id => id != player.Id && id != other.Id));
        await Frames(1);
        Require(match.Board.NodeOf(taken.InstanceId) == null && (!IsInstanceValid(moved) || !moved!.IsVisibleInTree()),
            "Changing the displayed seat left the previous seat's card on screen.");
        match.ShowPlayer(other.Id);

        // Six visible pile faces and the choice prompt's preview node are allocated at most.
        await Verify("wipe", wipe, choice, () =>
        {
            Require(originals.Values.All(node => !IsInstanceValid(node) || (node.Leaving && !node.IsVisibleInTree()
                    && node.MouseFilter == Control.MouseFilterEnum.Ignore && node.FocusMode == Control.FocusModeEnum.None))
                && match.Board.LiveNodes.All(node => node.Zone != BoardZone.Battlefield)
                && match.Vm.CurrentPrompt is YesNoPrompt, "The board or prompt was stale on the wipe's first frame.");
            Require(match.Seats(match.Vm.View).All(pair => pair.Plate.GraveButton.Count == 25),
                "A pile's count was stale on the wipe's first frame.");
        }, (7, 12, 6), moves.Select(move => Event("CardMovedEvent", move)).ToArray());

        var compact = match.Seats(match.Vm.View).First(pair => pair.Plate.Compact);
        Require(!compact.Plate.GraveButton.IsVisibleInTree(), "The compact pile fixture was visible.");
        match.ShowPlayer(compact.Player.Id);
        var grave = match.PlateOf(compact.Player.Id)!.GraveButton;
        Require(grave.IsVisibleInTree() && grave.FindChildren("*", "Control", true, false).OfType<CardNode>()
            .Where(card => card.IsVisibleInTree()).Select(card => card.Key)
            .SequenceEqual(compact.Player.Graveyard.TakeLast(3).Select(card => card.InstanceId)),
            "A newly visible pile did not show the current top cards immediately.");
        session.Show(state, priority);
        await Frames(16);
        var previousMatch = match.Board.NodeOf(first.InstanceId)!;
        var nextGame = Guid.NewGuid();
        session.Show(Change([masked, .. player.Battlefield.Cards.Skip(1)]) with { GameId = nextGame }, priority with { GameId = nextGame });
        await Frames(1);
        var replacement = match.Board.NodeOf(first.InstanceId);
        Require(replacement is { Face.IsHidden: true } && !ReferenceEquals(previousMatch, replacement)
            && (!IsInstanceValid(previousMatch) || !previousMatch.IsVisibleInTree()), "A new game retained the prior game's card.");
        Host.GoTo(Screens.MainMenu);
        await Frames(4);
        Require(!IsInstanceValid(match) && !CardNode.HasFrameWork && CardNode.BakedAlive == 0,
            "Closing the match with a capture backlog retained a card texture or a frame callback.");
    }

    private async Task Frames(int count)
    {
        var tree = GetTree();
        for (var i = 0; i < count; i++)
        {
            await ToSignal(tree, SceneTree.SignalName.ProcessFrame);
            if (!_measuring) continue;
            var now = Stopwatch.GetTimestamp();
            if (_previousFrame != 0) _frames.Add(Stopwatch.GetElapsedTime(_previousFrame, now).TotalMilliseconds);
            _previousFrame = now;
            _peakSlots = Math.Max(_peakSlots, _match!.ActiveCueSlots);
        }
    }

    private (GameStateDto State, GameStateDto Wipe) Table()
    {
        var empty = new ZoneDto([]);
        var players = _seats.Select((seat, index) =>
        {
            var cards = Enumerable.Range(0, 25).Select(n => new CardSnapshotDto(Guid.NewGuid(), $"Permanent {n + 1}",
                "", ["Creature"], 2, 2, false, false, []) { Zone = "Battlefield", OwnerId = seat }).ToArray();
            return new PlayerDto(seat, $"Seat {index + 1}", 40, false, ManaPoolDto.Empty, empty,
                new(cards), empty, empty, empty, empty);
        }).ToArray();

        var state = new GameStateDto(_game, 8, "DeclareAttackers", _seats[0], players, [], _seats[0],
            PriorityPlayerId: _seats[0], Format: "Commander", LethalCommanderDamage: 21);
        return (state, state with { Players = players.Select(player => player with
        {
            Battlefield = empty,
            Graveyard = new(player.Battlefield.Cards.Select(card => card with { Zone = "Graveyard" }).ToArray()),
        }).ToArray() });
    }

    private EventDto Event(string type, object detail) =>
        new(_game, type, DateTime.UnixEpoch, JsonSerializer.SerializeToElement(detail), ++_sequence);

    private async Task VerifySettingsKeyboard()
    {
        var modal = new SettingsModal(epicBuild: false);
        GetTree().CurrentScene.AddChild(modal);
        await Frames(14);

        async Task Press(Key key)
        {
            UiInput.Key(key);
            await Frames(2);
        }

        var window = GetTree().Root;
        await Press(Key.Tab);
        Require(window.GuiGetFocusOwner() is OptionButton, "Tab left Settings instead of moving to the profile.");
        await Press(Key.Enter);
        await Press(Key.Down);
        await Press(Key.Enter);
        Require(Host.Settings.AudioProfile == CueProfile.Essential, "The audio profile did not change by keyboard.");
        foreach (var bus in Enum.GetValues<CueBus>())
        {
            var (volume, _) = Host.Settings.Audio(bus);
            await Press(Key.Tab);
            Require(window.GuiGetFocusOwner() is HSlider { AccessibilityName.Length: > 0 }, $"Tab missed the labelled {bus} volume.");
            await Press(Key.Left);
            Require(Host.Settings.Audio(bus) == (volume - 1, false), $"{bus} volume did not change by keyboard.");
            await Press(Key.Tab);
            Require(window.GuiGetFocusOwner() is CheckButton { AccessibilityName.Length: > 0 }, $"Tab missed the labelled {bus} mute.");
            await Press(Key.Enter);
            Require(Host.Settings.Audio(bus) == (volume - 1, true), $"Muting {bus} changed its level.");
            await Press(Key.Enter);
            Require(Host.Settings.Audio(bus) == (volume - 1, false), $"Unmuting {bus} lost its stored level.");
            Host.Settings.SetAudio(bus, volume, false);
        }
        await Press(Key.Tab);
        await Press(Key.Enter);
        Require(!Host.Settings.MuteOnFocusLoss, "The focus preference did not change by keyboard.");
        await Press(Key.Enter);
        modal.QueueFree();
        Host.Settings.AudioProfile = CueProfile.Full;
        Host.CueAudio.ApplySettings();
    }

    private static void VerifySettings()
    {
        var path = $"user://cue-settings-{Guid.NewGuid():N}.cfg";
        try
        {
            using var legacy = new ConfigFile();
            legacy.SetValue("audio", "master_muted", true);
            Require(legacy.Save(path) == Error.Ok, "Could not write the legacy preferences fixture.");
            var settings = ClientSettings.Load(path);
            Require(settings.Audio(CueBus.Master) == (70, true) && settings.AudioProfile == CueProfile.Full
                && settings.Audio(CueBus.Music) == (100, false) && settings.MuteOnFocusLoss, "Legacy mute or default audio settings changed.");
            foreach (var bus in Enum.GetValues<CueBus>()) settings.SetAudio(bus, 31 + (int)bus, true);
            settings.AudioProfile = CueProfile.Essential;
            settings.MuteOnFocusLoss = false;
            settings.Save(path);
            var restarted = ClientSettings.Load(path);
            foreach (var bus in Enum.GetValues<CueBus>())
            {
                var (level, muted) = restarted.Audio(bus);
                Require((level, muted) == (31 + (int)bus, true), "A bus lost its saved gain or mute.");
                restarted.SetAudio(bus, level, false);
                Require(restarted.Audio(bus) == (level, false), "Unmuting changed the stored level.");
            }
            Require(restarted.AudioProfile == CueProfile.Essential && !restarted.MuteOnFocusLoss, "The profile or focus preference did not persist.");
        }
        finally { DirAccess.RemoveAbsolute(ProjectSettings.GlobalizePath(path)); }
    }

    private static double Percentile(List<double> times, double percentile)
    {
        times.Sort();
        return times[(int)Math.Ceiling(times.Count * percentile) - 1];
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private sealed class PlacedSession(Guid viewer, List<GameCommand> commands) : IGameSession
    {
        private readonly Queue<SessionMessage> _messages = new();
        private GameStateDto? _state;
        public Guid ViewerId => viewer;
        public GameStateDto? GetState() => _state;
        public bool TryDequeue(out SessionMessage message) => _messages.TryDequeue(out message!);

        public void Show(GameStateDto state, PromptDto prompt, params EventDto[] events)
        {
            _state = state;
            foreach (var e in events) _messages.Enqueue(new EventMessage(e));
            _messages.Enqueue(new PromptMessage(prompt));
        }

        public Task<SubmitResult> SubmitAsync(GameCommand command, CancellationToken ct = default)
        {
            commands.Add(command);
            return Task.FromResult(SubmitResult.Ok);
        }

        public Task ConcedeAsync() => Task.CompletedTask;
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
