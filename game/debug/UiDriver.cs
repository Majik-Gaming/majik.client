using Godot;
using Majik.Client.Game.Table;
using Majik.Client.Game.Table.Prompts;
using Majik.Client.Game.Ui.Builder;
using Majik.Client.Presentation.Match;
using Majik.Client.Presentation.Prompts;
using Majik.Client.Ui.Interaction;
using Majik.Core.Api.Commands;
using Majik.Core.Api.Dtos;
using MatchScreen = Majik.Client.Game.Scenes.Match;

namespace Majik.Client.Game.Debug;

/// <summary>How the driver reaches a control: the mouse (move, press, release at its centre) or
/// the keyboard only (Tab until it has focus, then Enter; Space for the big button, Esc to cancel).</summary>
public enum DriveInput { Mouse, Keyboard }

/// <summary>A click (or key) a player would make that did not work.</summary>
public sealed record DriverFailure(string Frame, string PromptKind, string Target, string NodePath, string Reason, string? Screenshot);

/// <summary>
/// Layer 2 of the visual check (debug only): answers a prompt the way a player would. It is told
/// WHAT to answer (a <see cref="GameCommand"/> from the scripted answerer, used only for its ids),
/// finds the on-screen control for each id, and sends real input events through the viewport.
/// A control that is missing, hidden, disabled, covered at its centre, unreachable by Tab, or a
/// click that produces no command (or a different one) is a <see cref="DriverFailure"/>; the
/// answer is then submitted directly so the game can go on.
/// </summary>
public partial class UiDriver : Node
{
    private readonly DriveInput _input;
    private readonly Func<string, string?> _capture;
    private MatchScreen? _match;
    private MatchViewModel? _vm;
    private PromptModel? _prompt;
    private GameCommand? _want;
    private readonly Queue<Step> _steps = new();
    private Step? _current;
    private int _phase;
    private int _frames;
    private double _wait;
    private int _tabs;
    private GameCommand? _sent;
    private string _frame = "";

    public UiDriver(DriveInput input, Func<string, string?> capture)
    {
        _input = input;
        _capture = capture;
    }

    public DriveInput Input => _input;
    public bool Busy => _phase != 0;

    /// <summary>Click-driven autoplay (#94, <c>--clicks</c>): a control that does not do the answer ends
    /// the run through <see cref="Unanswerable"/> instead of submitting the answer directly, so nothing
    /// reaches the engine except through the screen.</summary>
    public bool Strict { get; init; }

    /// <summary>Strict mode: called once with what could not be done (the prompt, the choice, why).</summary>
    public Action<string>? Unanswerable { get; init; }

    /// <summary>#150 (<c>--yield</c>): once per game, from turn 2 at a plain priority window, press F6 (the yield until
    /// your next turn) through <see cref="UiInput"/> before answering as usual.</summary>
    public bool YieldOnce { get; init; }

    private bool _yielded;
    public List<DriverFailure> Failures { get; } = new();

    /// <summary>Prompt kind → answers driven through the screen.</summary>
    public SortedDictionary<string, int> Exercised { get; } = new();

    /// <summary>Prompt kinds the client answered itself (auto-pass) before the driver acted.</summary>
    public SortedDictionary<string, int> AutoAnswered { get; } = new();

    /// <summary>Prompt notices seen (casts the engine took back, with its reason).</summary>
    public List<string> Notices { get; } = new();

    /// <summary>A step: find the control to act on (null = not on screen), and how. <c>Card</c>: the
    /// card it picks, which may be in the zone fan (no control of its own).</summary>
    private sealed record Step(string What, Func<Control?> Find, bool OnlyIfUnanswered = false, Key? Key = null, Guid? Card = null,
        string? Text = null, bool WaitForControl = false);

    public void Drive(MatchScreen match, MatchViewModel vm, PromptModel prompt, GameCommand want, string frame)
    {
        _match = match;
        _vm = vm;
        // CR 734.1: the engine reversed a cast and says why (a cast with no legal target, say).
        if (prompt.Notice is { } notice && !ReferenceEquals(prompt, _prompt)) Notices.Add(notice);
        _prompt = prompt;
        _takenFor.Clear();
        want = OnItsPile(prompt, want);
        _want = want;
        if (want is ActivateAbilityCommand or ActivateLoyaltyAbilityCommand or CastSpellCommand)
            _lastAction = $"{want.GetType().Name.Replace("Command", "")} {NameOf(want switch
            {
                ActivateAbilityCommand a => a.PermanentInstanceId,
                ActivateLoyaltyAbilityCommand l => l.PermanentInstanceId,
                CastSpellCommand c => c.CardInstanceId,
                _ => Guid.Empty,
            })}";
        _frame = frame;
        if (YieldOnce && !_yielded && want is PassPriorityCommand && vm.View.TurnNumber >= 2 && !match.Yield.On)
        {
            _yielded = true;
            Exercised["Yield(F6)"] = Exercised.GetValueOrDefault("Yield(F6)") + 1;
            GD.Print($"[via-ui] F6: yield until my next turn, from turn {vm.View.TurnNumber}");
            UiInput.Key(Key.F6);
        }
        _sent = null;
        _steps.Clear();
        _current = null;
        vm.Submitted -= OnSubmitted;
        vm.Submitted += OnSubmitted;
        _pileUse = PileUse(want);
        foreach (var s in Plan(prompt, want)) _steps.Enqueue(s);
        _phase = 1; // settle
        _frames = 0;
        _wait = 0;
    }

    private void OnSubmitted(GameCommand c) => _sent ??= c;

    // The last cast or activation asked for ("ActivateAbility Yawgmoth, Thran Physician"), to name
    // what an "up to" targets prompt belongs to in the log (#116).
    private string? _lastAction;

    private static string KindOf(PromptModel p) => p.GetType().Name.Replace("Prompt", "");

    // What the planned answer takes from a graveyard or exile (#153), or null. Read before the
    // answer: afterwards the card has left the pile.
    private string? _pileUse;

    private string? PileUse(GameCommand want)
    {
        var v = _vm!.View;
        string? Zone(Guid id) => v.Players.Any(p => p.Graveyard.Any(c => c.InstanceId == id)) ? "graveyard"
            : v.Players.Any(p => p.Exile.Any(c => c.InstanceId == id)) ? "exile" : null;
        string? Picks(string kind, IReadOnlyList<Guid> ids)
        {
            var zones = ids.Select(Zone).OfType<string>().ToList();
            return zones.Count == 0 ? null : $"{kind}({string.Join("+", zones.Distinct())}{(zones.Count > 1 ? ", several" : "")})";
        }
        return want switch
        {
            PlayLandCommand l => Zone(l.LandInstanceId) is { } z ? $"Land({z})" : null,
            CastSpellCommand c => Zone(c.CardInstanceId) is { } z ? $"Cast({z})" : null,
            ActivateAbilityCommand a => Zone(a.PermanentInstanceId) is { } z ? $"Ability({z})" : null,
            ChooseTargetsCommand t => Picks("Targets", t.TargetInstanceIds),
            ChoiceCommand c => Picks("Choice", c.SelectedInstanceIds),
            _ => null,
        };
    }

    // ── What to press for an answer ──────────────────────────────────────
    /// <summary>The graveyard or exile button (any player's) whose pile holds <paramref name="id"/>, or null.</summary>
    private Control? PileHolding(Guid id)
    {
        var v = _vm!.View;
        foreach (var (player, plate) in _match!.Seats(v))
        {
            if (player.Graveyard.Any(c => c.InstanceId == id)) return plate.GraveButton;
            if (player.Exile.Any(c => c.InstanceId == id)) return plate.ExileButton;
        }
        return null;
    }

    // Your own graveyard or exile pile holding the card you are about to play, cast or use.
    private Control? YourPileHolding(Guid id) =>
        _vm!.View.You.Graveyard.Any(c => c.InstanceId == id) ? _match!.YourPlate.GraveButton
        : _vm.View.You.Exile.Any(c => c.InstanceId == id) ? _match!.YourPlate.ExileButton : null;

    private bool InFan(Guid id) => _match!.Fan is { Held: false } fan && fan.Has(id);

    // A card of the board lying wholly under a fan that stands beside it (#153: your lands): a
    // player clicks the lit pile to put the cards away, then the card.
    private Step PutTheFanAway(Guid id) => new("the lit pile, to see the table", () =>
    {
        if (_match!.Fan is not { Held: false, Mode: FanMode.Beside } fan || fan.Has(id) || Card(id) is not { } card) return Skip;
        var covered = UiInput.PointsFor(card).All(p => fan.IdAt(card.GetGlobalTransformWithCanvas() * (card.Size * p)) != null);
        if (!covered || _prompt == null || ZoneFan.For(_prompt, _match.Vm.View) is not { } model) return Skip;
        return _match.PileControl(model.Groups[0].Pile);
    });

    // At a table of three or more only one other battlefield is drawn (#190): a player presses
    // "Show board" on the short plate before clicking a card over there.
    private PlayerView? HiddenBoardOf(Guid id) => _vm!.View.Others
        .FirstOrDefault(p => p.Id != _match!.Shown.Id && p.Battlefield.Any(c => c.InstanceId == id));

    private Step ShowBoardOf(Guid id) => new("Show board", () =>
        // A pick offered as a tile is answered in its window, which covers the plates.
        Tile(id) == null && HiddenBoardOf(id) is { } owner ? _match!.PlateOf(owner.Id)?.ShowBoardButton : Skip);

    private IEnumerable<Step> Plan(PromptModel prompt, GameCommand want)
    {
        var primary = new Step("the primary action", () => _match!.Cluster.Primary, Key: Key.Space);
        var modalPrimary = new Step("the modal's main button", ModalPrimary);
        Step CardOrTile(Guid id) => new($"card {NameOf(id)}", () => (Control?)Tile(id) ?? FromPile(id), Card: id);
        Step Tagged(string tag, string what) => new(what, () => ByTag(tag));

        switch (want)
        {
            case PassPriorityCommand:
                yield return primary;
                break;
            case PlayLandCommand l:
                if (YourPileHolding(l.LandInstanceId) is { } landPile) yield return new Step("the glowing pile", () => landPile);
                yield return CardOrTile(l.LandInstanceId);
                // A land with an ability it can use from the hand (cycling): the sheet asks which.
                yield return Tagged("land", "play it as a land") with { OnlyIfUnanswered = true };
                break;
            case CastSpellCommand c:
                // From a graveyard or exile (flashback): open the glowing pile, then its card.
                if (YourPileHolding(c.CardInstanceId) is { } castPile) yield return new Step("the glowing pile", () => castPile);
                yield return CardOrTile(c.CardInstanceId);
                // Several ways to cast: the sheet asks which.
                yield return Tagged($"cast:{c.CastOptionId}", "how to cast it") with { OnlyIfUnanswered = true };
                break;
            case TurnFaceUpCommand turn:
                yield return CardOrTile(turn.PermanentInstanceId);
                yield return Tagged($"turnup:{turn.OptionId}", "turn face up at the offered price");
                break;
            case ActivateAbilityCommand a:
                // An ability of a graveyard or exiled card (engine #3716): open the glowing pile first.
                if (YourPileHolding(a.PermanentInstanceId) is { } abilityPile) yield return new Step("the glowing pile", () => abilityPile);
                yield return CardOrTile(a.PermanentInstanceId);
                yield return Tagged($"ability:{a.AbilityId}|", "its ability in the menu") with { OnlyIfUnanswered = true };
                break;
            case ActivateLoyaltyAbilityCommand a:
                yield return CardOrTile(a.PermanentInstanceId);
                yield return Tagged($"ability:{a.LoyaltyAbilityId}|", "its ability in the menu") with { OnlyIfUnanswered = true };
                break;
            case ActivateManaAbilityCommand m:
                yield return CardOrTile(m.PermanentInstanceId);
                yield return new Step("its mana ability in the menu", () => ByTagPrefix("ability:", $"|{m.Color}")) { OnlyIfUnanswered = true };
                break;
            case MulliganCommand m:
                yield return new Step(m.Keep ? "Keep hand" : "Mulligan", () => ModalButton(m.Keep ? "Keep hand" : "Mulligan"));
                break;
            case ChooseCardsToBottomCommand b:
                foreach (var id in b.CardInstanceIds) yield return CardOrTile(id);
                yield return modalPrimary;
                break;
            case ChooseTargetsCommand t:
                foreach (var id in t.TargetInstanceIds)
                {
                    // A target in a graveyard or exile (#92, #153): the fan opens by itself; else the
                    // lit pile first, then its card.
                    if (PileHolding(id) is { } targetPile)
                        yield return new Step("the lit pile", () => InFan(id) ? Skip : targetPile) { OnlyIfUnanswered = true };
                    yield return ShowBoardOf(id) with { OnlyIfUnanswered = true };
                    yield return PutTheFanAway(id) with { OnlyIfUnanswered = true };
                    yield return new Step($"target {NameOf(id)}", () => Player(id) ?? FromPile(id) ?? Tile(id), Card: id) { OnlyIfUnanswered = true };
                }
                // A fan over a dimmed board has the confirm button; else the cluster. Space presses either.
                yield return new Step("the confirm action", () => _match!.Fan is { TakesScreen: true } ? ModalPrimary() : _match!.Cluster.Primary,
                    Key: Key.Space) { OnlyIfUnanswered = true };
                break;
            case ChooseXCommand x:
                foreach (var s in StepTo("", x.X)) yield return s;
                yield return modalPrimary;
                break;
            case ChooseModeCommand m:
                yield return Tagged($"mode:{m.ModeIndex}", $"mode {m.ModeIndex}");
                break;
            // The floating-mana window (CR 601.2h): step its rows to the plan's counts, then Pay. An
            // empty answer pays what it opens with.
            case ChooseManaCommand floating when prompt is PayManaPrompt { FloatingChoice: not null } choice:
                if (floating.Plan?.Assignments is { } assignments)
                    foreach (var s in StepRows(choice, assignments)) yield return s;
                yield return modalPrimary;
                break;
            case ChooseManaCommand { SourceInstanceIds.Count: 0 }:
                yield return primary;
                break;
            case ChooseManaCommand pay:
                foreach (var id in pay.SourceInstanceIds) yield return CardOrTile(id);
                yield return primary with { OnlyIfUnanswered = true };
                break;
            case CancelCastCommand:
                // On the board it is the cluster's "Cancel cast"; in a modal (modes, X, a choice) the modal's button.
                yield return new Step("Cancel", () => (Control?)_match!.Cluster.Secondary.FirstOrDefault(b => b.Text.StartsWith("Cancel", StringComparison.Ordinal)) ?? ByTag("cancel-cast"), Key: Key.Escape);
                break;
            case DeclareAttackersCommand a:
                if (prompt is AttackersPrompt { Proposal: { } attacks } && attacks.SequenceEqual(a.Attackers))
                {
                    yield return primary;
                    break;
                }
                foreach (var d in a.Attackers)
                {
                    // CR 508.1b: with more than one defender, choose it (its button) before the
                    // creature is sent in; a creature already at another is clicked again and moved.
                    var defender = d.DefenderId;
                    yield return new Step($"defender {NameOf(defender)}", () => DefenderButton(defender) is { } b && b.ThemeTypeVariation != Theme.NightglassTheme.V.DefenderChosen ? b : Skip);
                    yield return CardOrTile(d.AttackerInstanceId);
                }
                yield return primary;
                break;
            case DeclareBlockersCommand b:
                if (prompt is BlockersPrompt { Proposal: { } blocks } && blocks.SequenceEqual(b.Blockers))
                {
                    yield return primary;
                    break;
                }
                Guid? armedBlocker = null;
                foreach (var d in b.Blockers)
                {
                    if (armedBlocker != d.BlockerInstanceId) yield return CardOrTile(d.BlockerInstanceId);
                    yield return CardOrTile(d.AttackerInstanceId);
                    armedBlocker = prompt is BlockersPrompt offered && offered.Capacity(d.BlockerInstanceId) > 1
                        ? d.BlockerInstanceId : null;
                }
                yield return primary;
                break;
            case OrderTriggersCommand o:
                foreach (var s in Reorder(o.StackObjectIdsInOrder)) yield return s;
                yield return modalPrimary;
                break;
            case ChooseScryCommand s:
                foreach (var id in s.ToBottomInstanceIds) yield return CardOrTile(id);
                yield return modalPrimary;
                break;
            case ChooseSurveilCommand s:
                foreach (var id in s.ToGraveyardInstanceIds) yield return CardOrTile(id);
                yield return modalPrimary;
                break;
            case ChooseLibraryPickCommand { SelectedInstanceId: Guid id }:
                yield return CardOrTile(id);
                yield return modalPrimary;
                break;
            case ChooseLibraryPickCommand:
                yield return new Step(OptionalChoice.Decline(prompt)!, () => ModalButton(OptionalChoice.Decline(prompt)!));
                break;
            case ChooseFromRevealedCommand { InstanceId: Guid id }:
                yield return CardOrTile(id);
                yield return modalPrimary;
                break;
            case ChooseFromRevealedCommand:
                yield return new Step(OptionalChoice.TakeNothing, () => ModalButton(OptionalChoice.TakeNothing));
                break;
            // The words the question modal draws (#115: "Sacrifice a creature" / "Don't sacrifice").
            case ChooseYesNoCommand y when OptionalChoice.AnswersOf(prompt) is { } q:
                yield return new Step(y.Answer ? q.Yes : q.No, () => ModalButton(y.Answer ? q.Yes : q.No));
                break;
            case ChooseCardNameCommand name when prompt is CardNamePrompt named:
                if (TypesCardName(named, name))
                {
                    yield return Tagged(CardNameController.SearchTag, "the card name search") with { Text = name.Name };
                }
                else
                {
                    yield return new Step($"the seen name {name.Name}", () => All(ModalLayer).OfType<CardRow>()
                        .FirstOrDefault(row => row.IsVisibleInTree() && row.Card == name.Name));
                }
                yield return new Step($"Choose {name.Name}", () =>
                    ByTag(CardNameController.ChooseTag) is Button button && !button.Disabled && button.Text == $"Choose {name.Name}"
                        ? button : null, Key: Key.Enter, WaitForControl: true);
                break;
            case ChoiceCommand { YesNo: var yes } when prompt is ChoicePrompt { IsYesNo: true } && OptionalChoice.AnswersOf(prompt) is { } a:
                yield return new Step(yes ? a.Yes : a.No, () => ModalButton(yes ? a.Yes : a.No));
                break;
            case ChoiceCommand c when prompt is ChoicePrompt { IsOrderAll: true }:
                foreach (var s in Reorder(c.SelectedInstanceIds)) yield return s;
                yield return modalPrimary;
                break;
            case ChoiceCommand c when prompt is ChoicePrompt split && PromptSurfaces.For(split) == PromptSurface.ModalPiles:
                // The answer names pile one. All cards start there, so move its complement.
                foreach (var id in split.Options.Select(o => o.Id).Except(c.SelectedInstanceIds))
                    yield return CardOrTile(id);
                yield return modalPrimary;
                break;
            case ChoiceCommand c:
                foreach (var id in c.SelectedInstanceIds)
                {
                    yield return ShowBoardOf(id);
                    yield return PutTheFanAway(id);
                    yield return CardOrTile(id) with { Find = () => (Control?)ByTag(id.ToString()) ?? Tile(id) ?? FromPile(id) ?? Player(id) };
                }
                // Cards picked on the board (a discard from your hand, a pick beside the zone fan): the
                // cluster's button confirms.
                yield return new Step("the confirm button", () => ModalPrimary() ?? _match!.Cluster.Primary) { OnlyIfUnanswered = true };
                break;
            case ChooseDamageDivisionCommand d:
                foreach (var a in d.Allocations)
                    yield return new Step($"damage to {NameOf(a.TargetId)}", () => ByTag($"value:{a.TargetId}"), Text: a.Amount.ToString());
                yield return modalPrimary;
                break;
            default:
                yield return new Step($"(no on-screen mapping for {want.GetType().Name})", () => null);
                break;
        }
    }

    /// <summary>Steps that press + / - until the value labelled "value{tag}" reads <paramref name="target"/>
    /// (decided one press at a time, from what the screen shows).</summary>
    private IEnumerable<Step> StepTo(string tag, int target)
    {
        for (var i = 0; i < 40; i++)
            yield return new Step($"the stepper towards {target}", () =>
            {
                if (ByTag("value" + tag) is not Label l || !int.TryParse(l.Text, out var v) || v == target) return Skip;
                return ByTag((v < target ? "plus" : "minus") + tag);
            });
    }

    /// <summary>Plus and minus on the floating-mana rows until each row spends what the plan does,
    /// one press at a time, from the counts on screen.</summary>
    private IEnumerable<Step> StepRows(PayManaPrompt prompt, IReadOnlyList<UnitAssignmentDto> plan)
    {
        var want = new FloatingManaPick(prompt).Rows.Select(row => plan.Count(a => row.Keys.Contains(a.Unit))).ToList();
        int Shown(int row) => ByTag($"value:{row}") is Label l && int.TryParse(l.Text.Split(' ')[0], out var v) ? v : want[row];
        for (var i = 0; i < 40; i++)
            yield return new Step("the floating-mana steppers", () =>
            {
                var rows = Enumerable.Range(0, want.Count).ToList();
                if (rows.FirstOrDefault(r => Shown(r) < want[r], -1) is var below and >= 0
                    && ByTag($"plus:{below}") is BaseButton { Disabled: false } plus) return plus;
                return rows.FirstOrDefault(r => Shown(r) > want[r], -1) is var above and >= 0 ? ByTag($"minus:{above}") : Skip;
            });
    }

    /// <summary>Up presses (one per step, from the order on screen) until the list matches.</summary>
    private IEnumerable<Step> Reorder(IReadOnlyList<Guid> order)
    {
        var rank = order.Select((id, index) => (id, index)).ToDictionary(x => x.id, x => x.index);
        // Each Up swaps an inverted pair. Reversing the whole list takes at most this many swaps.
        for (var i = 0; i < (long)order.Count * (order.Count - 1) / 2; i++)
            yield return new Step("Up to reorder", () =>
            {
                var shown = ShownOrder();
                if (shown.Count != order.Count || shown.Distinct().Count() != order.Count || shown.Any(id => !rank.ContainsKey(id)))
                    return null;
                for (var k = 1; k < shown.Count; k++)
                    if (rank[shown[k]] < rank[shown[k - 1]]) return ByTag($"up:{k}");
                return Skip;
            });
    }

    // Both lists draw tagged rows in child order, even when the printed labels are identical.
    private List<Guid> ShownOrder() => All(ModalLayer).OfType<Control>()
        .Where(row => row.IsVisibleInTree() && row.HasMeta(ListController.OrderItemMeta))
        .Select(row => Guid.Parse(row.GetMeta(ListController.OrderItemMeta).AsString()))
        .ToList();

    /// <summary>A sentinel: this step has nothing left to do.</summary>
    private static readonly Control Skip = new();

    // ── Finding controls ─────────────────────────────────────────────────
    private Control ModalLayer => _match!.ModalLayer;

    private IEnumerable<Node> All(Node root)
    {
        foreach (var c in root.GetChildren())
        {
            if (c.IsQueuedForDeletion()) continue;
            yield return c;
            foreach (var d in All(c)) yield return d;
        }
    }

    private CardNode? Card(Guid id) => _match!.Board.NodeOf(id);

    // A permanent of a pile is taken as a player takes it: any one like it, so the pile's top is
    // clicked and the command may carry that one's id instead.
    private readonly Dictionary<Guid, Guid> _takenFor = new();

    private CardNode? FromPile(Guid id)
    {
        if (_match!.Board.NextOfPile(id) is not { } next) return Card(id);
        _takenFor[id] = next.Key;
        return next;
    }

    // An ability of a permanent under a pile: the same ability of the pile's top one.
    private GameCommand OnItsPile(PromptModel prompt, GameCommand want)
    {
        if (prompt is not PriorityPrompt p) return want;
        (Guid Permanent, Guid Ability)? Top(Guid permanent, Guid ability)
        {
            if (Card(permanent) is { Visible: true } || _match!.Board.NextOfPile(permanent) is not { } top) return null;
            var at = p.AbilitiesOf(permanent).ToList().FindIndex(a => a.AbilityId == ability);
            var theirs = p.AbilitiesOf(top.Key).ToList();
            return at >= 0 && at < theirs.Count ? (top.Key, theirs[at].AbilityId) : (top.Key, ability);
        }
        return want switch
        {
            ActivateAbilityCommand a when Top(a.PermanentInstanceId, a.AbilityId) is { } t =>
                a with { PermanentInstanceId = t.Permanent, AbilityId = t.Ability },
            ActivateManaAbilityCommand m when Card(m.PermanentInstanceId) is not { Visible: true }
                && _match!.Board.NextOfPile(m.PermanentInstanceId) is { } top => m with { PermanentInstanceId = top.Key },
            _ => want,
        };
    }

    private bool TypesCardName(CardNamePrompt prompt, ChooseCardNameCommand command) =>
        _input == DriveInput.Keyboard || prompt.Suggested.FirstOrDefault() != command.Name;

    private Control? Tile(Guid id) => All(ModalLayer).OfType<Control>()
        .FirstOrDefault(c => c.IsVisibleInTree() && c.HasMeta(ModalController.AnswerMeta) && (string)c.GetMeta(ModalController.AnswerMeta) == id.ToString()) is CardTile t
        ? t.GetChildren().OfType<CardNode>().FirstOrDefault() : null;

    private Control? ByTag(string tag) => All(ModalLayer).OfType<Control>()
        .FirstOrDefault(c => c.IsVisibleInTree() && c.HasMeta(ModalController.AnswerMeta) && (string)c.GetMeta(ModalController.AnswerMeta) == tag) is { } found
        ? found is CardTile t ? t.GetChildren().OfType<CardNode>().FirstOrDefault() : found : null;

    private Control? ByTagPrefix(string prefix, string suffix) => All(ModalLayer).OfType<Control>()
        .FirstOrDefault(c => c.IsVisibleInTree() && c.HasMeta(ModalController.AnswerMeta)
            && ((string)c.GetMeta(ModalController.AnswerMeta)) is var s && s.StartsWith(prefix, StringComparison.Ordinal) && s.EndsWith(suffix, StringComparison.Ordinal));

    private Button? DefenderButton(Guid id) => _match!.Cluster.Defenders
        .FirstOrDefault(b => b.GetMeta(Table.ActionCluster.DefenderMeta).AsString() == id.ToString());

    private Control? Player(Guid id)
    {
        return _match!.PlateOf(id)?.LifeRing;
    }

    private IEnumerable<Button> ModalButtons() => All(ModalLayer).OfType<Button>().Where(b => b.IsVisibleInTree() && !b.HasMeta(ModalController.AnswerMeta));

    private static bool IsPrimary(Button b) => b.ThemeTypeVariation == Theme.NightglassTheme.V.Primary;

    private Control? ModalPrimary() => ModalButtons().FirstOrDefault(IsPrimary);

    private Control? ModalButton(string text) => ModalButtons().FirstOrDefault(b => b.Text == text);

    private string NameOf(Guid id)
    {
        if (_match!.Board.NodeOf(id) is { } n && n.Face.Name.Length > 0) return n.Face.Name;
        var v = _vm!.View;
        return id == v.You.Id ? "You" : v.OtherName(id) is { } other ? other
            : v.FindCard(id) is { } card ? $"{card.Name} ({ZoneName(id)})" : id.ToString()[..8];
    }

    /// <summary>Where a card off the board is, for a failure line ("Bot's graveyard").</summary>
    private string ZoneName(Guid id)
    {
        var v = _vm!.View;
        foreach (var p in v.Others.Prepend(v.You))
        {
            var whose = p.Id == v.ViewerId ? "your" : $"{p.ShortName}'s";
            if (p.Graveyard.Any(c => c.InstanceId == id)) return $"{whose} graveyard";
            if (p.Exile.Any(c => c.InstanceId == id)) return $"{whose} exile";
        }
        return "on the board";
    }

    // ── Running the steps ────────────────────────────────────────────────
    public override void _Process(double delta)
    {
        if (_phase == 0 || _vm == null || _match == null) return;
        _frames++;
        _wait += delta;
        switch (_phase)
        {
            case 1: // settle: let moves finish before measuring where to click
                if (_sent != null) { Count(AutoAnswered); _auto = true; _phase = 4; _wait = 0; return; }
                if (_frames < 4 || _wait < 0.3 || _match.Board.LiveNodes.Any(n => n.IsMoving) || _match.Fan is { IsMoving: true }) return;
                if (MissingBoardNode() is { } missing)
                {
                    Fail(missing, null, "PickHomes homes it on the board, but BoardView has no node for it (#102)");
                    if (Strict) return;
                }
                _phase = 2;
                NextStep();
                break;
            case 2: // act on the current step
                if (Acknowledge(_match)) return; // a reveal or look came up meanwhile
                Act();
                break;
            case 3: // a step was sent: give the UI a few frames to react
                if (_frames < 3) return;
                NextStep();
                break;
            case 4: // every step done: wait for the command, then for the prompt to change
                if (_sent == null)
                {
                    if (_wait < 4) return;
                    Fail(_current?.What ?? "the answer", null, "no command was submitted within 4 s of the last input");
                    return;
                }
                if (_wait > 10 || !ReferenceEquals(_vm.CurrentPrompt, _prompt) || _vm.LastRejection != null || _vm.Ended != null)
                {
                    if (_vm.LastRejection != null && ReferenceEquals(_vm.CurrentPrompt, _prompt))
                        GD.Print($"[via-ui] refused after input: {_vm.LastRejection}");
                    Finish();
                }
                break;
        }
    }

    // ── #164: a reveal or look notice is answered on screen like any prompt ─────────
    private int _ackStage;
    private int _ackFrames;
    private bool _ackBlind;
    private Node? _ackShell;

    /// <summary>The reveal or look notice shown, acknowledged through <see cref="UiInput"/> (a click on OK by
    /// mouse, Enter by keyboard), one stage a frame. True while a notice is shown (the caller waits).</summary>
    public bool Acknowledge(MatchScreen match)
    {
        if (match.Reveal.Open is not { } shell) { _ackShell = null; return false; }
        // Each notice starts afresh: its own time to settle and its own half second.
        if (!ReferenceEquals(shell, _ackShell)) { _ackShell = shell; _ackStage = 0; _ackFrames = 0; _ackBlind = false; }
        if (shell.FindChildren("*", nameof(Button), true, false).OfType<Button>()
                .FirstOrDefault(b => b.HasMeta(ModalController.AnswerMeta) && (string)b.GetMeta(ModalController.AnswerMeta) == RevealNoticeLayer.OkTag && b.IsVisibleInTree()) is not { } ok)
            return true; // not laid out yet
        if (++_ackFrames < 3) return true; // let the modal open and settle
        if (_input == DriveInput.Keyboard)
        {
            if (_ackStage == 0) { UiInput.Key(Key.Enter); _ackStage = 2; Count(Exercised, "RevealNotice"); }
            return true;
        }
        var at = UiInput.PointInWindow(ok, new Vector2(0.5f, 0.5f), out var window);
        switch (_ackStage)
        {
            case 0:
                UiInput.Move(at);
                _ackStage = 1;
                break;
            case 1:
                if (window.GuiGetHoveredControl() is var hovered && !UiInput.Hits(ok, hovered))
                {
                    // Still opening, or a card in flight over it: look again for half a second.
                    if (++_ackFrames < 33) { UiInput.Move(at); break; }
                    // Nothing at all under the pointer (seen on the hidden desktop once the viewer has
                    // lost): a real click tells whether the button can be pressed; only if the
                    // notice stays is it a failure.
                    if (hovered == null && !_ackBlind)
                    {
                        _ackBlind = true;
                        GD.Print($"[via-ui] {_frame} RevealNotice: nothing reports under the pointer; clicking OK anyway");
                        UiInput.Click(at, MouseButton.Left);
                        Count(Exercised, "RevealNotice(unhovered)");
                        _ackStage = 2;
                        _ackFrames = 3;
                        break;
                    }
                    var by = hovered?.GetPath().ToString() ?? "nothing that takes the mouse";
                    var reason = $"covered by {by}: a player cannot click it";
                    Failures.Add(new DriverFailure(_frame, "RevealNotice", "OK on the reveal notice", ok.GetPath().ToString(), reason,
                        _capture($"fail-reveal-{_frame}")));
                    GD.PrintErr($"[via-ui] FAIL {_frame} RevealNotice: OK {reason}");
                    if (Strict) Unanswerable?.Invoke($"the reveal notice's OK is {reason}");
                    _ackStage = 2;
                    _ackFrames = 3;
                    break;
                }
                UiInput.Click(at, MouseButton.Left);
                Count(Exercised, "RevealNotice");
                _ackStage = 2;
                _ackFrames = 3;
                break;
            default: // a click did not close it: try again after a moment
                if (++_ackFrames > 30) { _ackStage = 0; _ackFrames = 3; }
                break;
        }
        return true;
    }

    private static void Count(SortedDictionary<string, int> into, string kind) => into[kind] = into.GetValueOrDefault(kind) + 1;

    private void NextStep()
    {
        _frames = 0;
        _wait = 0;
        _tabs = 0;
        _scrolls = 0;
        while (_steps.Count > 0)
        {
            var s = _steps.Dequeue();
            if (s.OnlyIfUnanswered && _sent != null) continue;
            _current = s;
            _phase = 2;
            return;
        }
        _phase = 4;
        _wait = 0;
        if (_sent != null) Verify();
    }

    private void Act()
    {
        var step = _current!;
        if (_sent != null && step.OnlyIfUnanswered) { NextStep(); return; }
        if (_input == DriveInput.Keyboard && step.Key is Key key)
        {
            if (step.WaitForControl && !ControlReady(step)) return;
            SendKey(key);
            _phase = 3;
            _frames = 0;
            return;
        }
        if (step.Card is Guid inFan && _match!.Fan is { Held: false } fan && fan.Has(inFan))
        {
            if (_input == DriveInput.Mouse) ClickInFan(step, fan, inFan);
            else KeyInFan(step, fan, inFan);
            return;
        }
        var target = step.Find();
        if (ReferenceEquals(target, Skip)) { NextStep(); return; }
        if (target == null || !GodotObject.IsInstanceValid(target))
        {
            // A step that follows an answer the UI already sent (a menu that never opened because
            // the card had one ability) is not needed.
            if (_sent != null) { NextStep(); return; }
            if (step.WaitForControl && _wait < 10) return;
            Fail(step.What, null, "no control for it on screen");
            return;
        }
        if (!target.IsVisibleInTree()) { Fail(step.What, target, "its control is hidden"); return; }
        if (target is BaseButton { Disabled: true }) { Fail(step.What, target, "its control is disabled"); return; }
        if (_input == DriveInput.Mouse) Click(step, target);
        else Tab(step, target);
    }

    private bool ControlReady(Step step)
    {
        if (step.Find() is { } control && GodotObject.IsInstanceValid(control) && control.IsVisibleInTree()) return true;
        if (_wait >= 10) Fail(step.What, null, "the search result did not become ready");
        return false;
    }

    private int _clickStage;
    private bool _auto;

    private int _point;
    private int _scrolls;

    private void Click(Step step, Control target)
    {
        var points = UiInput.PointsFor(target);
        var at = UiInput.PointInWindow(target, points[_point], out var window);
        if (_clickStage == 0)
        {
            // A card scrolled out of a list (its second row): turn the wheel over the
            // list, as a player would, until it is in view.
            if (UiInput.ScrolledAway(target) is { } list)
            {
                if (++_scrolls > 40) { Fail(step.What, target, $"scrolled out of view in {list.GetPath()} and the wheel does not bring it back"); _scrolls = 0; return; }
                UiInput.Wheel(UiInput.PointInWindow(list, new Vector2(0.5f, 0.5f), out _), down: UiInput.IsBelow(target, list));
                return;
            }
            UiInput.Move(at);
            _clickStage = 1;
            return;
        }
        if (_clickStage == 1)
        {
            // Hit test: the control under the point must be the target (or inside it).
            var hovered = window.GuiGetHoveredControl();
            _clickStage = 0;
            // The point must also be inside every clipping parent: a clipped part only hits the list.
            if (!UiInput.Hits(target, hovered) || UiInput.Clipped(target, points[_point]))
            {
                if (++_point < points.Length) return; // try the next visible part
                _point = 0;
                Fail(step.What, target, $"covered everywhere a player would click (last by {(hovered == null ? "nothing that takes the mouse" : hovered.GetPath().ToString())})");
                return;
            }
            _point = 0;
            MenuRowNote(target);
            UiInput.Click(at, MouseButton.Left);
            if (step.Text is { } text) ReplaceText(text);
            _phase = 3;
            _frames = 0;
        }
    }

    // The zone fan (#166), as a player does it: move to the card's place on the arc (the magnifier
    // brings it up under the pointer), then click inside the card where it is now.
    private void ClickInFan(Step step, FanView fan, Guid id)
    {
        if (fan.PointFor(id) is not Vector2 point) { Fail(step.What, fan, "the fan has no place for it"); return; }
        var at = UiInput.PointInWindow(fan, (point - fan.GetGlobalRect().Position) / fan.Size, out var window);
        if (_clickStage == 0)
        {
            UiInput.Move(at);
            _clickStage = 1;
            _frames = 0;
            return;
        }
        if (_frames < 3 || fan.IsMoving) return;
        _clickStage = 0;
        var hovered = window.GuiGetHoveredControl();
        if (hovered != fan) { Fail(step.What, fan, $"the fan is covered (by {hovered?.GetPath().ToString() ?? "nothing that takes the mouse"})"); return; }
        if (fan.IdAt(point) != id || fan.CardRect(id)?.HasPoint(point) != true)
        {
            Fail(step.What, fan, "the card is not under the pointer once the magnifier is on it");
            return;
        }
        UiInput.Click(at, MouseButton.Left);
        _phase = 3;
        _frames = 0;
    }

    // Keyboard: arrows to the card, one key per two frames, then Enter.
    private void KeyInFan(Step step, FanView fan, Guid id)
    {
        if (_frames < 2 || fan.IsMoving) return;
        _frames = 0;
        if (++_tabs > 140) { Fail(step.What, fan, "not reachable with the arrow keys"); return; }
        // Beside the board the arrows belong to the fan only once Tab has reached it.
        if (fan.Mode == FanMode.Beside && !fan.HasFocus())
        {
            SendKey(Key.Tab);
            return;
        }
        switch (fan.StepsTo(id))
        {
            case 0 when fan.HasFocus():
                SendKey(Key.Enter);
                _phase = 3;
                break;
            case 0: // focus is on a button: an arrow brings it back to the fan
                SendKey(Key.Right);
                break;
            case var steps:
                SendKey(steps is < 0 ? Key.Left : Key.Right);
                break;
        }
    }

    private void Tab(Step step, Control target)
    {
        var owner = target.GetViewport().GuiGetFocusOwner();
        if (owner == target)
        {
            MenuRowNote(target);
            if (step.Text is { } text) ReplaceText(text);
            else SendKey(Key.Enter);
            _phase = 3;
            _frames = 0;
            return;
        }
        if (_frames < 2) return; // one key per two frames: focus moves are processed in between
        _frames = 0;
        if (++_tabs > 90)
        {
            Fail(step.What, target, $"not reachable with Tab (focus stayed on {owner?.GetPath().ToString() ?? "nothing"})");
            return;
        }
        if (target.FocusMode != Control.FocusModeEnum.All)
        {
            Fail(step.What, target, "it cannot take keyboard focus");
            return;
        }
        SendKey(Key.Tab);
    }

    private static void SendKey(Key key) => UiInput.Key(key);

    private static void ReplaceText(string text)
    {
        UiInput.Key(Key.A, ctrl: true);
        UiInput.Type(text);
    }

    // #114: a row of a permanent's ability menu, answered on screen (the click-driven games list these).
    private static void MenuRowNote(Control target)
    {
        if (target is Majik.Client.Game.Theme.AbilityRowButton row)
            GD.Print($"[via-ui] ability menu row: [{row.Row.Cost}] {row.PlainText}{(row.Row.From is { } f ? $" (from {f})" : "")} of {row.GetParent()?.GetChildCount() ?? 0} rows");
    }

    // ── Results ──────────────────────────────────────────────────────────
    private void Verify()
    {
        if (_sent == null || _want == null) return;
        if (Summary(_sent) == Summary(Taken(_want))) return;
        var reason = $"the screen sent {Summary(_sent)}, the answer was {Summary(_want)}";
        Failures.Add(new DriverFailure(_frame, KindOf(_prompt!), _want.GetType().Name, "", reason, null));
        if (Strict) Unanswerable?.Invoke(Describe(_want.GetType().Name, reason));
    }

    // The answer with each pile member replaced by the one that was clicked for it.
    private GameCommand Taken(GameCommand want)
    {
        Guid T(Guid id) => _takenFor.GetValueOrDefault(id, id);
        return want switch
        {
            ChooseTargetsCommand t => t with { TargetInstanceIds = t.TargetInstanceIds.Select(T).ToArray() },
            ChooseManaCommand m => m with { SourceInstanceIds = m.SourceInstanceIds.Select(T).ToArray() },
            ChoiceCommand c => c with { SelectedInstanceIds = c.SelectedInstanceIds.Select(T).ToArray() },
            _ => want,
        };
    }

    /// <summary>What a strict run could not do: the prompt (kind, text, frame), the choice and the
    /// answer it stood for, and why.</summary>
    private string Describe(string what, string reason) =>
        $"no control on screen does it: {KindOf(_prompt!)} prompt \"{_prompt!.Text}\" ({_frame}): {what} (answer {Summary(_want!)}): {reason}";

    /// <summary>A command by type and the ids it carries (order-free where the UI may order differently).</summary>
    public static string Summary(GameCommand c) => c switch
    {
        ChooseTargetsCommand t => $"Targets[{string.Join(",", t.TargetInstanceIds.Order())}]",
        DeclareAttackersCommand a => $"Attack[{string.Join(",", a.Attackers.Select(x => $"{x.AttackerInstanceId}>{x.DefenderId}").Order())}]",
        DeclareBlockersCommand b => $"Block[{string.Join(",", b.Blockers.Select(x => $"{x.BlockerInstanceId}>{x.AttackerInstanceId}"))}]",
        ChooseManaCommand m => $"Mana[{string.Join(",", m.SourceInstanceIds.Order())}" +
            $"{string.Concat(m.Plan?.Assignments?.OrderBy(a => a.Unit).Select(a => $";{a.Unit}={a.Pays}") ?? [])}]",
        ChooseCardsToBottomCommand b => $"Bottom[{string.Join(",", b.CardInstanceIds.Order())}]",
        ChooseScryCommand s => $"Scry[{string.Join(",", s.ToBottomInstanceIds.Order())}]",
        ChooseSurveilCommand s => $"Surveil[{string.Join(",", s.ToGraveyardInstanceIds.Order())}]",
        ChooseDamageDivisionCommand d => $"Damage[{string.Join(",", d.Allocations.OrderBy(a => a.TargetId).Select(a => $"{a.TargetId}={a.Amount}"))}]",
        OrderTriggersCommand o => $"OrderTriggers[{string.Join(",", o.StackObjectIdsInOrder)}]",
        ChoiceCommand ch when string.Equals(ch.Kind, "SplitIntoPiles", StringComparison.OrdinalIgnoreCase) =>
            $"Choice[{ch.YesNo}|{string.Join(",", ch.SelectedInstanceIds.Order())}]",
        ChoiceCommand ch => $"Choice[{ch.YesNo}|{string.Join(",", ch.SelectedInstanceIds)}]",
        // The seat fills in the player; the scripted answerer already did.
        _ => (c with { PlayerId = Guid.Empty }).ToString(),
    };

    /// <summary>#102: every candidate <see cref="PickHomes"/> homes on the board must have a node in
    /// the real board (a card or stack node) or be a player with a life sphere; null when all do.</summary>
    private string? MissingBoardNode()
    {
        var v = _vm!.View;
        foreach (var id in PickHomes.OnBoardCandidates(_prompt!, v))
        {
            var node = Player(id) ?? _match!.Board.NodeOf(id);
            if (node != null && GodotObject.IsInstanceValid(node)) continue;
            // Its board is not the one drawn: its home is that plate's "Show board".
            if (HiddenBoardOf(id) is { } owner && _match!.PlateOf(owner.Id)?.ShowBoardButton.IsVisibleInTree() == true) continue;
            var name = v.FindCard(id)?.Name ?? v.Stack.FirstOrDefault(s => s.Id == id)?.Description ?? id.ToString();
            return $"candidate {name}";
        }
        return null;
    }

    private void Fail(string what, Control? target, string reason)
    {
        var shot = _capture($"fail-{_input.ToString().ToLowerInvariant()}-{_frame}");
        var failure = new DriverFailure(_frame, KindOf(_prompt!), what, target?.GetPath().ToString() ?? "", reason, shot);
        Failures.Add(failure);
        GD.PrintErr($"[via-ui] FAIL {_frame} {failure.PromptKind}: {what}: {reason} {failure.NodePath}");
        if (Strict)
        {
            // Never answer behind the screen's back: the run ends here.
            _steps.Clear();
            _phase = 0;
            _clickStage = 0;
            _vm!.Submitted -= OnSubmitted;
            Unanswerable?.Invoke(Describe(what, reason));
            return;
        }
        // Keep the game going: answer directly (the failure is already recorded).
        _steps.Clear();
        if (_sent == null && ReferenceEquals(_vm!.CurrentPrompt, _prompt)) _ = _vm.Submit(_want!);
        _sent ??= _want;
        _phase = 4;
        _wait = 0;
        _clickStage = 0;
    }

    private void Finish()
    {
        if (_sent != null && !_auto && Failures.All(f => f.Frame != _frame))
        {
            Count(Exercised);
            if (_pileUse != null)
            {
                Count(Exercised, _pileUse);
                GD.Print($"[via-ui] from a pile: {_pileUse} (turn {_vm!.View.TurnNumber})");
            }
        }
        _pileUse = null;
        _auto = false;
        _phase = 0;
        _vm!.Submitted -= OnSubmitted;
    }

    private void Count(SortedDictionary<string, int> into)
    {
        var kind = _prompt switch
        {
            ChoicePrompt { IsModes: true } => "Choice(modes)",
            ChoicePrompt { IsOrderAll: true } => "Choice(order)",
            _ => KindOf(_prompt!),
        };
        if (_want is CancelCastCommand) kind += "(cancel)";
        if (_prompt is CardNamePrompt named && _want is ChooseCardNameCommand name)
        {
            kind += TypesCardName(named, name) ? "(typed)" : "(suggested)";
            if (ReferenceEquals(into, Exercised))
                GD.Print($"[via-ui] {named.SourceCardName}: chose {name.Name} (turn {_vm!.View.TurnNumber})");
        }
        // #116: an "up to" targets prompt answered with no target (the primary's "No target").
        if (_want is ChooseTargetsCommand { TargetInstanceIds.Count: 0 } && _prompt is TargetsPrompt { MinTargets: 0 } t)
        {
            kind += "(no target)";
            if (ReferenceEquals(into, Exercised)) GD.Print($"[via-ui] no target: \"{t.Text}\" (turn {_vm!.View.TurnNumber}, after {_lastAction ?? "nothing"}, stack top {_vm.View.Stack.FirstOrDefault()?.Description ?? "none"})");
        }
        into[kind] = into.GetValueOrDefault(kind) + 1;
    }
}
