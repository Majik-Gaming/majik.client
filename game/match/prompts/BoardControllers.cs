using Majik.Client.Presentation.Cards;
using Godot;
using Majik.Client.Game.Theme;
using Majik.Client.Game.Ui;
using Majik.Client.Presentation.Match;
using Majik.Client.Presentation.Prompts;
using Majik.Client.Ui.Board;
using Majik.Client.Ui.Interaction;
using Majik.Core.Api.Dtos;
using MatchScreen = Majik.Client.Game.Scenes.Match;
using V = Majik.Client.Game.Theme.NightglassTheme.V;

namespace Majik.Client.Game.Table.Prompts;

/// <summary>Priority (CR 117): click a glowing card to play or cast it, a permanent to activate
/// one of its listed abilities; the big button passes (or lets the top of the stack resolve).</summary>
public sealed class PriorityController(MatchScreen screen, PriorityPrompt prompt) : PromptController(screen)
{
    public override bool? Picked(Guid permanentId) => null;

    private bool _passed;

    public override bool Asks => !_passed;

    private AbilityMenuPanel? _menu;
    private Guid? _menuPermanent;

    public override void Enter()
    {
        if (YieldNow()) { _passed = true; return; }
        if (!Debug.Autoplay.Active && AutoPass.ShouldPass(prompt, View, Screen.Settings.FullControl, Screen.Settings.PhaseStops))
        {
            _passed = true;
            Cluster.Set("Passing", "Nothing to play here.");
            Cluster.SetPrimary(PriorityCopy.Primary(View), null);
            Submit(Intents.Pass());
            return;
        }
        Show();
    }

    /// <summary>F6 (#150): with the yield on, pass this plain priority window; false when it is off or
    /// this is your next turn's first priority (the yield ends there and the window is shown).</summary>
    public bool YieldNow()
    {
        if (Screen.Yield.Decide(prompt, View) != YieldDecision.Pass) return false;
        Cluster.Set("Yielding", "Passing until your next turn.");
        Cluster.SetPrimary(PriorityCopy.Primary(View), null);
        Cluster.SetSecondary(FullControlToggle(Screen), YieldToggle(Screen));
        Submit(Intents.Pass());
        return true;
    }

    public override void Refresh()
    {
        if (_menuPermanent is Guid id && View.PhasedOut(id) != null) CloseMenu();
        Show();
    }

    private void Show()
    {
        Cluster.Set(PriorityCopy.Heading(prompt, View), PriorityCopy.Hint(prompt, View));
        Cluster.SetPrimary(PriorityCopy.Primary(View) + "  ·  Space", () => Submit(Intents.Pass()));
        Cluster.SetSecondary(FullControlToggle(Screen), YieldToggle(Screen));
        Cluster.Primary.CallDeferred(Control.MethodName.GrabFocus);
    }

    public override void Exit()
    {
        CloseMenu();
        CloseHow();
    }

    private void CloseMenu()
    {
        _menu?.Close();
        _menu = null;
        _menuPermanent = null;
    }

    public override void CardClicked(CardNode node)
    {
        if (node.Card is not { } card) return;
        // A card in your hand or command zone: everything the prompt lists for it (play, cast, an ability).
        if (node.Zone is BoardZone.Hand or BoardZone.Command || prompt.PlayableLandIds.Contains(card.InstanceId) || prompt.CastableCardIds.Contains(card.InstanceId))
        {
            Act(card.InstanceId);
            return;
        }
        // A permanent (#114): every ability it has, offered ones live and the rest greyed with the
        // engine's reason; a lone offered ability, or a permanent with only mana abilities, still acts on
        // the click (#135: any other ability, offered or greyed, opens the menu).
        var rows = AbilityMenu.For(prompt, card, Vm.Cards.Printed(card.Name)?.OracleText);
        if (AbilityMenu.ActsAtOnce(rows))
        {
            Submit(rows.First(r => r.Enabled).Command!);
            return;
        }
        if (AbilityMenu.Opens(rows)) Menu(node, rows);
    }

    /// <summary>The cards in your <paramref name="zone"/> (graveyard / exile) the prompt lets you do
    /// something with: cast them (flashback, from exile), play them, or use an ability (engine #3716),
    /// for the pile's count and the cards its fan lights (<see cref="PickHomes.InPile"/>).</summary>
    public IReadOnlyList<Guid> CastableFrom(string zone) => PickHomes.InPile(prompt, View, View.You.Id, zone);

    public override (IReadOnlyList<Guid> Ids, bool Choose) Pile(Guid ownerId, string zone) =>
        (ownerId == View.You.Id ? CastableFrom(zone) : [], false);

    public override void PilePicked(Guid cardInstanceId) => Cast(cardInstanceId);

    public override string PileVerb(Guid ownerId, string zone) => OnlyCasts(zone) ? "cast" : "use";

    /// <summary>Cast or use a card from your hand, graveyard or exile (CR 601.2b, 602): at once when
    /// the prompt lists one thing to do with it that spends no permanent, else a sheet of the engine's labels (cast normally,
    /// a pitch cost, flashback, play it as a land, cycle it).</summary>
    public void Cast(Guid cardInstanceId) => Act(cardInstanceId);

    /// <summary>Every lit card in <paramref name="zone"/> is only castable (the fan says "cast"), not used for an ability.</summary>
    public bool OnlyCasts(string zone) => CastableFrom(zone).All(id => !prompt.AbilitiesOf(id).Any(a => a.Kind != "Mana"));

    private void Act(Guid cardInstanceId)
    {
        if (View.FindCard(cardInstanceId) is not { } card) return;
        var zone = View.You.Graveyard.Contains(card) ? "Graveyard" : View.You.Exile.Contains(card) ? "Exile"
            : View.You.Command.Contains(card) ? CommanderReadout.Zone : "Hand";
        var rows = CardActions.For(prompt, card, Vm.Cards.Printed(card.Name)?.OracleText, zone);
        if (CardActions.ActsAtOnce(rows)) Submit(rows[0].Command);
        else if (rows.Count > 0) AskHow(card.Name, rows);
    }

    // Several things to do, or a cost that spends a permanent. Only choosing a row submits.
    private ModalShell? _how;

    private void AskHow(string cardName, IReadOnlyList<CardAction> rows)
    {
        CloseHow();
        var (title, question) = CardActions.Sheet(cardName.Length > 0 ? cardName : "this card", rows);
        var sheet = _how = new ModalShell().Set(title, question);
        sheet.PanelWidth = Tokens.CastChoiceWidth;
        sheet.GuiInput += e =>
        {
            if (e is not InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.Left } click
                || sheet.Frame.GetGlobalRect().HasPoint(click.GlobalPosition)) return;
            sheet.AcceptEvent();
            CloseHow();
        };
        foreach (var r in rows)
            sheet.Body.AddChild(ModalController.Tagged(new RichRow(r.Text, () =>
            {
                CloseHow();
                Submit(r.Command);
            }, minHeight: 48), r.Tag));
        sheet.AddButton("Cancel", V.Secondary, CloseHow);
        Screen.ModalLayer.AddChild(sheet);
        if (Screen.LeftPress is { } point && rows.Any(r => r.SpendsOther)) sheet.KeepClearOfOpeningClick(point);
        sheet.EnsureFocus(0);
    }

    private void CloseHow()
    {
        _how?.Close();
        _how = null;
    }

    public override void Cancel()
    {
        CloseMenu();
        CloseHow();
    }

    private void Menu(CardNode node, IReadOnlyList<AbilityMenuRow> rows)
    {
        // Beside the clicked card (#114), never at the mouse: the anchor is the card as drawn
        // (turned when tapped), in the modal layer's coordinates.
        CloseMenu();
        var layer = Screen.ModalLayer;
        _menuPermanent = node.Card?.InstanceId;
        var menu = _menu = new AbilityMenuPanel(rows, () => Drawn(node, layer), r =>
        {
            _menu = null;
            _menuPermanent = null;
            if (r.Command is { } command) Submit(command);
        });
        layer.AddChild(menu);
    }

    private static Rect2 Drawn(CardNode node, Control layer)
    {
        if (!GodotObject.IsInstanceValid(node) || !node.IsInsideTree()) return new Rect2(layer.Size / 2, Vector2.Zero);
        var xf = layer.GetGlobalTransformWithCanvas().AffineInverse() * node.GetGlobalTransformWithCanvas();
        var s = node.Size;
        var corners = new[] { xf * Vector2.Zero, xf * new Vector2(s.X, 0), xf * new Vector2(0, s.Y), xf * s };
        var min = new Vector2(corners.Min(p => p.X), corners.Min(p => p.Y));
        var max = new Vector2(corners.Max(p => p.X), corners.Max(p => p.Y));
        return new Rect2(min, max - min);
    }
}

/// <summary>Choose targets (CR 601.2c): click glowing cards, players or spells; confirm at any count
/// the requirement allows (<see cref="TargetPick"/>; "up to one" confirms with "No target", CR 115.1b,
/// #116; the heading says "Target 1 of 2" when there are several requirements). A legal
/// target in a graveyard or exile lights that pile (cyan, either player's) and opens it in the zone
/// fan by itself, where a click picks it like a click on the board (#92, #153). With nothing else to
/// target the fan has the screen and its own buttons. While casting, Esc or Cancel
/// takes the cast back; an ability's activation has no cancel at its targets yet (engine gap,
/// Majik-Gaming-LLC/majik#4343).</summary>
public sealed class TargetsController(MatchScreen screen, TargetsPrompt prompt) : PromptController(screen)
{
    public override bool? Picked(Guid permanentId) =>
        _pick.Selected.Contains(permanentId) ? true : _pick.Candidates.Contains(permanentId) ? false : null;

    private readonly TargetPick _pick = new(prompt);
    private Guid? _hover;
    private PromptFan? _fan;

    public override bool OwnsFan => ZoneFan.Opens(prompt);

    // Choosing targets is the middle of a cast or an activation: the board you chose from stays.
    public override bool HalfMade => true;

    public override void Enter()
    {
        if (ZoneFan.Opens(prompt)) _fan = new PromptFan(Screen, prompt, Pick);
        Show();
    }

    public override void Refresh()
    {
        if (_hover is Guid id && View.PhasedOut(id) != null) _hover = null;
        foreach (var gone in _pick.Selected.Where(id => View.PhasedOut(id) != null).ToList()) _pick.Toggle(gone);
        Show();
    }

    public override void Exit() => _fan?.Release();

    /// <summary>"2 of up to 2" while several can be chosen, else null.</summary>
    private string? Counter => _pick.Max > 1 ? FanCopy.Counter(_pick.Selected.Count, _pick.Min, prompt.MaxTargets is null ? null : _pick.Max) : null;

    private void Show()
    {
        if (_fan is { Beside: false })
        {
            ShowInFan(_fan);
            return;
        }
        var hint = _pick.IsFree
            ? "The engine sent no list of legal targets: click any card or player and the engine will check it."
            : PickHomes.TargetHint(prompt, View, fanOpen: _fan is { Away: false } && !Screen.IsBrowsing);
        var chosen = _pick.Selected.Count == 0 ? null
            : "[b]Chosen:[/b] " + ManaPick.Counted(_pick.Selected.Select(NameOf));
        var hovered = _hover is Guid h && !_pick.Selected.Contains(h) ? $"[color=#{Tokens.CyanBright.ToHtml(false)}]{NameOf(h)}[/color]" : null;
        var info = string.Join("\n", new[] { hovered, _fan != null ? Counter : null, chosen }.Where(s => s != null));
        Cluster.Set(prompt.Text, hint, info.Length > 0 ? info : null);
        // "No target" / "Choose none" with nothing chosen on an "up to" requirement (CR 115.1b, #116).
        Cluster.SetPrimary(_pick.PrimaryLabel(NameOf), _pick.CanConfirm ? () => Submit(_pick.Command()) : null);
        // Esc clears a pick first; with nothing picked it takes the cast back (CR 601.2).
        var clear = new SecondaryAction(_pick.Selected.Count > 0 || !prompt.CanCancelCast ? "Clear  ·  Esc" : "Clear", Clear, _pick.Selected.Count > 0);
        if (prompt.CanCancelCast)
            Cluster.SetSecondary(clear, new SecondaryAction(_pick.Selected.Count > 0 ? "Cancel" : "Cancel  ·  Esc", () => Submit(Intents.CancelCast())));
        else Cluster.SetSecondary(clear);
        _fan?.Show(_pick.Selected, "");
    }

    // Nothing to target outside the piles: the fan has the screen, the words and the buttons.
    private void ShowInFan(PromptFan fan)
    {
        Cluster.Set("Answer the question", "");
        Cluster.SetPrimary("Answer above", null);
        Cluster.SetSecondary();
        var sub = Counter ?? (ZoneFan.For(prompt, View) is { } m ? FanCopy.ZoneSub(m.ChoosableCount, m.Cards.Count) : "");
        var buttons = new List<Button> { PromptFan.ConfirmButton(_pick.PrimaryLabel(NameOf), _pick.CanConfirm, () => Submit(_pick.Command())) };
        if (_pick.Selected.Count > 0 && _pick.Max > 1) buttons.Add(UiKit.Button("Clear", NightglassTheme.V.Secondary, Clear));
        if (OptionalChoice.CancelLabel(prompt) is { } cancel)
            buttons.Add(ModalController.Tagged(UiKit.Button(cancel, NightglassTheme.V.Secondary, () => Submit(Intents.CancelCast())), "cancel-cast"));
        fan.Show(_pick.Selected, sub, buttons.ToArray());
    }

    public override void Primary()
    {
        if (_fan is { Beside: false }) _fan.Confirm();
        else base.Primary();
    }

    private void Clear()
    {
        foreach (var id in _pick.Selected.ToList()) _pick.Toggle(id);
        Show();
        Restyle();
    }

    public override void Cancel()
    {
        if (_pick.Selected.Count > 0 || !prompt.CanCancelCast) Clear();
        else Submit(Intents.CancelCast());
    }

    public override void CardClicked(CardNode node) =>
        Pick(node.Zone == BoardZone.Stack ? node.Key : node.Card?.InstanceId ?? Guid.Empty);

    private void Pick(Guid id)
    {
        if (_pick.Toggle(id))
        {
            Show();
            Restyle();
        }
    }

    public override bool TogglePile(PileRef pile)
    {
        if (_fan?.Toggle(pile) != true) return false;
        Show();
        return true;
    }

    public override (IReadOnlyList<Guid> Ids, bool Choose) Pile(Guid ownerId, string zone) =>
        (PickHomes.InPile(prompt, View, ownerId, zone), true);

    public override void PlayerClicked(Guid playerId)
    {
        if (_pick.Toggle(playerId))
        {
            Show();
            Restyle();
        }
    }

    public override void Hover(CardNode? node)
    {
        var id = node == null ? (Guid?)null : node.Zone == BoardZone.Stack ? node.Key : node.Card?.InstanceId;
        if (id is Guid g && !_pick.CanSelect(g)) id = null;
        if (id == _hover) return;
        _hover = id;
        Show();
        Restyle();
    }

    public override bool PlayerSelectable(Guid playerId) => _pick.CanSelect(playerId);

    public override bool PlayerChosen(Guid playerId) => _pick.Selected.Contains(playerId);

    public override string? PlateStatus(Guid playerId) =>
        PlayerSelectable(playerId) && !_pick.IsFree ? "Legal target" : null;

    public override CardLook Look(CardView card, BoardZone zone, CardLook fallback)
    {
        if (_pick.Selected.Contains(card.InstanceId) || _hover == card.InstanceId) return new CardLook(CardGlow.Chosen, false);
        if (_pick.IsFree && zone == BoardZone.Battlefield) return new CardLook(CardGlow.Selectable, false);
        return fallback;
    }

    public override (string? Text, CardGlow Colour) Tag(CardView card, BoardZone zone) =>
        _pick.Selected.Contains(card.InstanceId) ? ("Target", CardGlow.Chosen) : (null, CardGlow.None);

    public override CardLook StackLook(StackItemView item, CardLook fallback) =>
        _pick.Selected.Contains(item.Id) || _hover == item.Id ? new CardLook(CardGlow.Chosen, false) : fallback;

    // While you choose: arrows from your spell to the hovered and chosen candidates. Objects
    // already on the stack draw their own arrows from StackItemView.Targets (Match.StackArrows).
    public override IEnumerable<Arrow> Arrows()
    {
        // From your spell being cast (the top stack entry, CR 601.2a), else your topmost object
        // on the stack (an ability being activated is not shown on the stack: no arrow then).
        var mine = View.Stack.FirstOrDefault(s => s.IsBeingCast && s.ControllerId == View.ViewerId)
            ?? View.Stack.FirstOrDefault(s => s.ControllerId == View.ViewerId);
        if (mine == null || Screen.Board.RectOf(mine.Id) is not Rect2 from) yield break;
        foreach (var id in _pick.Selected.Concat(_hover is Guid h ? [h] : []).Distinct())
            if (Screen.TargetRect(id, View) is var (rect, depth, aim)) yield return Arrow.Between(from, rect, Tokens.Cyan, depth, aim);
    }

    public override void DebugStage()
    {
        // In the fan a pick is staged (as many as may be chosen); on the board a hover.
        if (_fan != null)
        {
            foreach (var c in ZoneFan.PileCandidates(prompt).Take(Math.Min(_pick.Max, 2))) _fan.DebugPick(c.InstanceId);
            return;
        }
        _hover = _pick.Candidates.FirstOrDefault(id => View.FindCard(id) != null);
        if (_hover == Guid.Empty) _hover = _pick.Candidates.FirstOrDefault();
        Show();
        Restyle();
    }
}

/// <summary>Declare attackers (CR 508.1): click glowing creatures to send them in at the chosen
/// defender. With more than one legal defender (CR 508.1b) the cluster shows them all: pick one
/// there, by its number key or on the table. Clicking an attacker again arms it, and the next
/// defender picked moves that creature alone. A creature that must attack is tagged; the button stays
/// disabled, with the reason, until the declaration obeys the prompt's requirements and restrictions.</summary>
public sealed class AttackersController(MatchScreen screen, AttackersPrompt prompt) : PromptController(screen)
{
    public override bool? Picked(Guid permanentId) => null;


    private readonly AttackPlan _plan = Plan(screen, prompt);

    // The first defender in turn order, never the board shown: looking at a board chooses nothing.
    private static AttackPlan Plan(MatchScreen screen, AttackersPrompt prompt)
    {
        var view = screen.Vm.View;
        var legal = prompt.Options?.SelectMany(o => o.DefenderIds).ToHashSet() ?? [];
        var first = AttackDefenders.List(legal, view).FirstOrDefault()?.Id
            ?? view.Others.FirstOrDefault(p => !p.HasLost)?.Id ?? screen.Shown.Id;
        return new AttackPlan(prompt, first);
    }

    private IReadOnlyList<AttackDefender> Defenders => AttackDefenders.List(_plan.Defenders, View);

    public override bool HalfMade => _plan.Attackers.Count > 0 || _plan.Armed != null;

    // At a table the defender is named even when only one is legal: nothing to choose, but whom a
    // creature attacks still shows before the first click.
    private bool Named => _plan.HasDefenderChoice || TableFocus.HasChoice(View) && _plan.Defenders.Count == 1;

    public override void Enter() => Show();

    public override void Refresh() => Show();

    private void Show()
    {
        var choice = _plan.HasDefenderChoice;
        var hint = _plan.Armed is Guid armed
            ? $"Choose what {NameOf(armed)} attacks. Click it again to pull it back."
            : choice ? $"Creatures you click attack {DefenderName(_plan.Next)}. Click an attacker to move it."
            : Named ? $"Creatures you click attack {DefenderName(_plan.Next)}. Click again to pull one back."
            : "Click a glowing creature to send it in. Click again to pull it back.";
        var problem = _plan.Problem;
        var reason = problem == null ? null : $"[color=#{Tokens.Danger.ToHtml(false)}]{CombatCopy.Reason(problem, NameOf)}[/color]";
        var reviewing = prompt.Proposal != null;
        var title = reviewing ? "Review your attack" : prompt.EligibleAttackerIds.Count == 0 ? "No creature can attack" : "Choose your attackers";
        Cluster.Set(title, hint, reason);
        var current = _plan.Armed is Guid moved ? _plan.DefenderOf(moved) : _plan.Next;
        Cluster.SetDefenders(!choice ? [] : Defenders.Select((d, i) => new DefenderChoice(d.Id, d.Name,
            i < 9 ? (i + 1).ToString() : null, d.Id == current, _plan.CanPick(d.Id), () => Pick(d.Id))).ToArray());
        var n = _plan.Attackers.Count;
        Cluster.SetPrimary(n == 0 ? "No attacks  ·  Space" : $"Attack with {n}  ·  Space",
            problem == null ? () => Submit(_plan.Command()) : null, n == 0 ? V.Primary : V.Attack);
        Cluster.SetSecondary(
            reviewing ? new SecondaryAction("Restore proposal", () => { _plan.RestoreProposal(); Changed(); })
                : new SecondaryAction(Named ? $"Attack {DefenderName(_plan.Next)} with all" : "Attack with all",
                    () => { _plan.All(); Changed(); }, prompt.EligibleAttackerIds.Count > 0),
            new SecondaryAction("Clear  ·  Esc", () => { _plan.Clear(); Changed(); }, n > 0));
        if (problem == null && !Cluster.DefenderFocused) Cluster.Primary.CallDeferred(Control.MethodName.GrabFocus);
    }

    private string DefenderName(Guid id) => Defenders.FirstOrDefault(d => d.Id == id)?.Name ?? NameOf(id);

    private void Changed()
    {
        Show();
        Restyle();
    }

    private void Pick(Guid defender)
    {
        if (_plan.Pick(defender)) Changed();
    }

    public override bool KeyPressed(Key key)
    {
        var i = key >= Key.Key1 && key <= Key.Key9 ? (int)(key - Key.Key1) : key >= Key.Kp1 && key <= Key.Kp9 ? (int)(key - Key.Kp1) : -1;
        var list = Defenders;
        if (i < 0 || !_plan.HasDefenderChoice || i >= list.Count) return false;
        Pick(list[i].Id);
        return true;
    }

    public override void Cancel()
    {
        _plan.Clear();
        Changed();
    }

    public override void CardClicked(CardNode node)
    {
        if (node.Card is not { } c) return;
        if (_plan.Pick(c.InstanceId) || _plan.Toggle(c.InstanceId)) Changed();
    }

    public override void PlayerClicked(Guid playerId) => Pick(playerId);

    public override bool PlayerSelectable(Guid playerId) => _plan.CanPick(playerId);

    public override bool PlayerChosen(Guid playerId) =>
        _plan.HasDefenderChoice && playerId == (_plan.Armed is Guid a ? _plan.DefenderOf(a) : _plan.Next);

    private int Coming(IReadOnlyList<Guid> attackers) => attackers.Sum(id => View.FindCard(id)?.Power ?? 0);

    private bool IsNext(Guid id) => Named && _plan.Armed == null && id == _plan.Next;

    public override string? PlateStatus(Guid playerId)
    {
        if (playerId == View.ViewerId) return null;
        var at = _plan.AttackersOf(playerId);
        // Mockup wording: what the defender may take (blocks can lower it).
        if (at.Count > 0) return $"Taking up to {Coming(at)}" + (IsNext(playerId) ? " · next" : "");
        return IsNext(playerId) ? "Next attack goes here" : _plan.CanPick(playerId) ? "Can be attacked" : null;
    }

    public override CardLook Look(CardView card, BoardZone zone, CardLook fallback) =>
        _plan.IsAttacking(card.InstanceId)
            ? new CardLook(CombatGlow.Attacker(declared: true), false)
            // A planeswalker or battle that can be picked now: a target (cyan).
            : _plan.CanPick(card.InstanceId) ? new CardLook(CardGlow.Selectable, false)
            : fallback;

    public override (string? Text, CardGlow Colour) Tag(CardView card, BoardZone zone)
    {
        if (_plan.DefenderOf(card.InstanceId) is Guid at)
            return (!Named ? "Attacking"
                : $"→ {DefenderName(at)}{(_plan.Armed == card.InstanceId ? " · move" : "")}", CardGlow.Attacking);
        var coming = _plan.AttackersOf(card.InstanceId);
        if (coming.Count > 0) return ($"Taking up to {Coming(coming)}", CardGlow.Attacking);
        if (IsNext(card.InstanceId)) return ("Next attack", CardGlow.Attacking);
        // CR 508.1d: "attacks each combat if able".
        if (_plan.MustAttack(card.InstanceId)) return ("Must attack", CardGlow.Playable);
        return (null, CardGlow.None);
    }

    public override IEnumerable<Arrow> Arrows()
    {
        // Board E: no line across the board; an ember marker under the defender's life total.
        // One marker per player under attack: the head only, just under the defender's plate,
        // pointing up at it. (DrawArrow stops 34 px short of the target, so the target is 34 px
        // above where the tip should be.) At a table the short plates have no room under them
        // for it: the attackers' tags and the plates' totals say it.
        if (TableFocus.HasChoice(View)) yield break;
        foreach (var defender in View.Others)
        {
            if (_plan.AttackersOf(defender.Id).Count == 0 || PlateFoot(defender.Id) is not Vector2 foot) continue;
            var tip = foot + new Vector2(0, 2);
            yield return new Arrow(tip + new Vector2(0, 120), tip - new Vector2(0, 34), Tokens.Ember, Shaft: false);
        }
    }

    public override void DebugStage()
    {
        if (prompt.EligibleAttackerIds.Count > 0)
        {
            _plan.Toggle(prompt.EligibleAttackerIds[0]);
            // With a choice the staged board shows an attacker being moved.
            if (_plan.HasDefenderChoice) _plan.Toggle(prompt.EligibleAttackerIds[0]);
        }
        Changed();
    }
}

/// <summary>Declare blockers (CR 509.1): click one of your glowing creatures, then the attacker it blocks.</summary>
public sealed class BlockersController(MatchScreen screen, BlockersPrompt prompt) : PromptController(screen)
{
    public override bool? Picked(Guid permanentId) => null;

    private readonly BlockPlan _plan = new(prompt);

    public override bool HalfMade => _plan.Blocks.Count > 0 || _plan.Armed != null;

    public override Guid? BlockingAgainst => prompt.AttackerIds.Select(id => View.HolderOf(id)?.Id).FirstOrDefault(id => id != null);

    public override void Enter() => Show();

    public override void Refresh() => Show();

    private void Show()
    {
        var blocks = _plan.Blocks;
        var lines = blocks.Select(b => $"[color=#{Tokens.Green.ToHtml(false)}][b]{NameOf(b.Blocker)}[/b][/color] blocks {NameOf(b.Attacker)}.")
            .Concat(prompt.AttackerIds.Where(a => !_plan.IsBlocked(a))
                .Select(a => $"[color=#{Tokens.Danger.ToHtml(false)}][b]{NameOf(a)}[/b][/color] is unblocked ({View.FindCard(a)?.Power ?? 0} power)."))
            .ToList();
        var hint = _plan.Eligible.Count == 0 ? WhatHappens()
            : _plan.Armed is Guid armed ? BlockHint(armed)
            : "Click one of your glowing creatures, then the attacker it should block.";
        // Engine #3702: the button stays disabled, with the reason, until the blocks are legal.
        var problem = _plan.Problem;
        if (problem != null) lines.Insert(0, $"[color=#{Tokens.Danger.ToHtml(false)}]{CombatCopy.Reason(problem, NameOf)}[/color]");
        var reviewing = prompt.Proposal != null;
        var title = reviewing ? "Review your blocks" : _plan.Eligible.Count == 0 ? "No creature can block" : "Choose your blockers";
        Cluster.Set(title, hint, string.Join("\n", lines));
        var n = blocks.Select(b => b.Blocker).Distinct().Count();
        Cluster.SetPrimary(n == 0 ? "No blocks  ·  Space" : $"Block with {n}  ·  Space", problem == null ? () => Submit(_plan.Command()) : null,
            n == 0 ? V.Primary : V.Block);
        var clear = new SecondaryAction("Clear blocks  ·  Esc", () => { _plan.Clear(); Changed(); }, n > 0 || _plan.Armed != null);
        Cluster.SetSecondary(reviewing
            ? [new SecondaryAction("Restore proposal", () => { _plan.RestoreProposal(); Changed(); }), clear]
            : [clear]);
        if (problem == null) Cluster.Primary.CallDeferred(Control.MethodName.GrabFocus);
    }

    private string BlockHint(Guid blocker)
    {
        if (_plan.AvailableSlots(blocker) > 0 && !_plan.Attackers.Any(_plan.CanAssign))
            return $"No attacker can take another block from {NameOf(blocker)}.";
        if (prompt.Capacity(blocker) == 1) return $"Now click the attacker {NameOf(blocker)} should block.";
        var slots = SlotsLeft(blocker);
        if (_plan.AvailableSlots(blocker) == 0) return $"{NameOf(blocker)} has {slots}. Click a glowing attacker to remove that block.";
        return $"{NameOf(blocker)} has {slots}. Click a glowing attacker to add or remove its block.";
    }

    private string SlotsLeft(Guid blocker)
    {
        var count = _plan.AvailableSlots(blocker);
        return $"{count} {(count == 1 ? "slot" : "slots")} left";
    }

    private void Changed()
    {
        Show();
        Restyle();
    }

    // With nothing able to block, the hint says what happens next instead of repeating the headline.
    private string WhatHappens()
    {
        var hits = prompt.AttackerIds.Select(a => View.FindCard(a)).Where(c => c != null).ToList();
        if (hits.Count == 1) return $"{hits[0]!.Name} deals {hits[0]!.Power ?? 0} to you.";
        return $"{hits.Count} attackers deal {hits.Sum(c => c!.Power ?? 0)} to you.";
    }

    public override void Cancel()
    {
        _plan.Clear();
        Changed();
    }

    public override void CardClicked(CardNode node)
    {
        if (node.Card is { } c && _plan.Click(c.InstanceId)) Changed();
    }

    public override string? PlateStatus(Guid playerId)
    {
        // CR 506.2: the active player is the attacking player.
        if (playerId != View.ViewerId) return playerId == View.ActivePlayerId ? $"Attacking with {prompt.AttackerIds.Count}" : null;
        var unblocked = prompt.AttackerIds.Where(a => !_plan.IsBlocked(a)).ToList();
        return unblocked.Count == 0 ? null : $"Taking {unblocked.Sum(a => View.FindCard(a)?.Power ?? 0)}";
    }

    public override CardLook Look(CardView card, BoardZone zone, CardLook fallback)
    {
        // The blocker being assigned and the assigned ones: green; the attackers it may block: cyan.
        if (_plan.Armed == card.InstanceId || _plan.AssignedCount(card.InstanceId) > 0) return new CardLook(CombatGlow.Blocker(assigned: true), false);
        // Show the pairs the armed blocker can add or remove, even at capacity.
        if (_plan.CanAssign(card.InstanceId)) return new CardLook(CombatGlow.AttackerToBlock, false);
        return fallback;
    }

    public override (string? Text, CardGlow Colour) Tag(CardView card, BoardZone zone)
    {
        var blocker = card.InstanceId;
        var assigned = _plan.AssignedCount(blocker) > 0;
        if (prompt.Capacity(blocker) > 1) return (SlotsLeft(blocker), assigned ? CardGlow.Blocking : CardGlow.Playable);
        if (assigned) return ("Blocking", CardGlow.Blocking);
        if (!prompt.AttackerIds.Contains(card.InstanceId)) return (null, CardGlow.None);
        // CR 509.1b-c: display the attacker's offered blocker counts or requirement.
        var rule = prompt.RuleFor(card.InstanceId);
        return (CombatCopy.BlockRuleTag(rule?.MinBlockers ?? 1, rule?.MustBeBlockedByAllAble == true, rule?.MaxBlockers) ?? "Attacking", CardGlow.Attacking);
    }

    public override IEnumerable<Arrow> Arrows()
    {
        foreach (var (blocker, attacker) in _plan.Blocks)
            if (CentreOf(blocker) is Vector2 from && CentreOf(attacker) is Vector2 to)
                yield return new Arrow(from, to, Tokens.Green, Head: false);
        // Board E: no line across the board. While any attacker is unblocked, an ember marker
        // just over your plate (pointing down at it) and "Taking N" on the plate.
        if (prompt.AttackerIds.All(_plan.IsBlocked)) yield break;
        if (PlateHead(View.ViewerId) is not Vector2 head) yield break;
        var tip = head - new Vector2(0, 2);
        yield return new Arrow(tip - new Vector2(0, 120), tip + new Vector2(0, 34), Tokens.Ember, Shaft: false);
    }

    public override void DebugStage()
    {
        if (prompt.EligibleBlockerIds.Count > 0 && prompt.AttackerIds.Count > 0)
        {
            _plan.Click(prompt.EligibleBlockerIds[0]);
            _plan.Click(prompt.AttackerIds[0]);
        }
        Changed();
    }
}

/// <summary>Pay mana: automatic by default (a setting); otherwise pay automatically, or click
/// your permanents to choose the sources, or cancel the cast when the engine offers it.</summary>
public sealed class ManaController(MatchScreen screen, PayManaPrompt prompt) : PromptController(screen)
{
    // A payment the client sends itself offers nothing: the board must not make room for it.
    public override bool? Picked(Guid permanentId) =>
        _sources.Contains(permanentId) ? true
        : !_auto && View.You.Battlefield.Any(c => c.InstanceId == permanentId && c.Highlight == CardHighlight.Selectable) ? false : null;

    private bool _auto;

    // Paying is the middle of casting.
    public override bool HalfMade => true;

    private readonly List<Guid> _sources = new();

    // CR 107.4f: Phyrexian pips, each paid with mana or 2 life (one toggle per pip). The engine
    // never pays life unasked; when it says it cannot pay automatically, the pips start on life.
    private readonly PhyrexianChoice _phyrexian = new(prompt.PhyrexianPips, lifeFirst: !prompt.CanAutoPay);

    private bool PaysImmediately => ManaPick.PaysImmediately(prompt, Screen.Settings.AutoPayMana,
        scripted: Debug.Autoplay.Active || Autoload.SessionHost.Instance.Args.Has("gallery"));

    public override void Enter()
    {
        if (PaysImmediately)
        {
            Cluster.Set("Paying mana", "");
            Cluster.SetPrimary("Paying", null);
            _auto = true;
            Submit(Intents.AutoPayMana());
            return;
        }
        Show();
    }

    public override void Refresh()
    {
        if (!PaysImmediately || Vm.LastRejection != null) Show();
    }

    private void Show()
    {
        // The engine's payment view when it sends one ("Pay {1}{R} for Lightning Bolt"); else
        // today's wording from the stack.
        var spell = View.Stack.FirstOrDefault(s => s.ControllerId == View.ViewerId)?.Description;
        var heading = prompt.Heading ?? (spell != null ? $"Pay for {spell}" : "Pay the cost");
        // What each chosen source can make, against the engine's cost (the engine decides at payment).
        var chosen = _sources
            .Select(id => View.You.Battlefield.FirstOrDefault(c => c.InstanceId == id) is { } c ? (NameOf(id), c.ProducedManaColors) : (NameOf(id), ""))
            .ToList();
        var info = ManaPick.ChosenLine(chosen, prompt.Raw.ManaPayment?.RemainingCost) ?? prompt.Remaining;
        if (_phyrexian.Any)
        {
            ShowPhyrexian(heading, info);
            return;
        }
        var preference = prompt.CanAutoPay ? ManaPick.PreferenceLine(prompt.Preference) : null;
        if (preference != null)
            info = info == null ? preference : $"{preference}\n{info}";
        Cluster.Set(heading,
            prompt.FloatingPaysAll ? ManaPick.FloatingPaysHint(prompt.CanCancel)
            : prompt.CanAutoPay
                ? preference == null ? "Pay automatically, or click your lands and other mana sources to choose them."
                    : "Click your lands or other mana sources to choose your own payment."
                // The prompt carries no reason today (ManaPaymentViewDto has none).
                : ManaPick.NoAutoPayHint(null, prompt.CanCancel),
            info == null ? null : ManaBbcode.Pips(info));
        var actions = new List<SecondaryAction>();
        if (prompt.CanAutoPay)
        {
            Cluster.SetPrimary("Pay automatically  ·  Space", () => Submit(Intents.AutoPayMana()));
            if (!prompt.FloatingPaysAll)
                actions.Add(new($"Pay with {_sources.Count} chosen", () => Submit(Intents.PayMana(_sources)), _sources.Count > 0));
        }
        else Cluster.SetPrimary($"Pay with {_sources.Count} chosen  ·  Space", _sources.Count > 0 ? () => Submit(Intents.PayMana(_sources)) : null);
        if (prompt.CanCancel) actions.Add(new SecondaryAction("Cancel  ·  Esc", () => Submit(Intents.CancelCast())));
        Cluster.SetSecondary(actions.ToArray());
    }

    /// <summary>A cost with Phyrexian pips: a toggle per pip (mana or 2 life), then pay; the mana
    /// part is paid automatically unless sources are chosen.</summary>
    private void ShowPhyrexian(string heading, string? info)
    {
        var life = prompt.LifeTotal;
        var line = _phyrexian.Line(life) + (info == null ? "" : "  ·  " + info);
        Cluster.Set(heading, "Choose mana or 2 life for each Phyrexian symbol, then pay. Click your mana sources to choose them yourself.",
            ManaBbcode.Pips(line));
        var pay = _phyrexian.CanPay(life)
            ? (Action)(() => Submit(_sources.Count > 0 ? Intents.PayMana(_sources, _phyrexian.LifePips) : Intents.AutoPayMana(_phyrexian.LifePips)))
            : null;
        Cluster.SetPrimary((_sources.Count > 0 ? $"Pay with {_sources.Count} chosen" : "Pay") + "  ·  Space", pay);
        var actions = new List<SecondaryAction>();
        for (var i = 0; i < _phyrexian.Pips.Count; i++)
        {
            var pip = i;
            actions.Add(new SecondaryAction(_phyrexian.Label(pip), () => { _phyrexian.Toggle(pip); Show(); }, Toggled: _phyrexian.IsLife(pip),
                Tooltip: "Pay this symbol with one mana of its colour or with 2 life"));
        }
        if (prompt.CanCancel) actions.Add(new SecondaryAction("Cancel  ·  Esc", () => Submit(Intents.CancelCast())));
        Cluster.SetSecondary(actions.ToArray());
    }

    public override void Cancel()
    {
        if (prompt.CanCancel) Submit(Intents.CancelCast());
    }

    // Picking by hand (no auto-pay): Space on a focused lit source picks it, as Enter does;
    // anywhere else Space pays with what is chosen.
    public override void Primary()
    {
        if ((!prompt.CanAutoPay || _phyrexian.Any) && Screen.GetViewport().GuiGetFocusOwner() is CardNode { Card: { Highlight: CardHighlight.Selectable } } node
            && node.Zone == BoardZone.Battlefield)
        {
            CardClicked(node);
            return;
        }
        base.Primary();
    }

    public override void CardClicked(CardNode node)
    {
        if (prompt.FloatingPaysAll || node.Card is not { } c || node.Zone != BoardZone.Battlefield || !View.You.Battlefield.Contains(c)) return;
        if (!_sources.Remove(c.InstanceId)) _sources.Add(c.InstanceId);
        Show();
        Restyle();
    }

    public override CardLook Look(CardView card, BoardZone zone, CardLook fallback) =>
        _sources.Contains(card.InstanceId) ? new CardLook(CardGlow.Chosen, false)
        // What is being paid for, when it is not on the stack yet (an ability's source permanent,
        // or the spell's card): ember, the stack's colour.
        : prompt.PaysFor is { } pays && card.InstanceId == pays.SourceCardId && !PaidEntryOnStack ? new CardLook(CardGlow.Attacking, false)
        : fallback;

    private bool PaidEntryOnStack => prompt.PaysFor is { StackEntryId: Guid e } && View.Stack.Any(s => s.Id == e);

    // On the stack: the entry being paid for stays lit; the rest dim.
    public override CardLook StackLook(StackItemView item, CardLook fallback) =>
        prompt.PaysFor is { } pays && (PaidEntryOnStack || View.Stack.Any(s => s.SourceCardId == pays.SourceCardId))
            ? item.Id == pays.StackEntryId || (!PaidEntryOnStack && item.SourceCardId == pays.SourceCardId)
                ? new CardLook(CardGlow.Attacking, false) : fallback with { Dim = true }
            : fallback;
}

/// <summary>A choice of cards from your own hand (a discard: the cleanup discard down to the
/// maximum hand size, CR 514.1, engine #3714): click the cards in your hand, then confirm. The
/// engine's label is the heading; the button stays disabled until the count is right.</summary>
public sealed class HandPickController(MatchScreen screen, ChoicePrompt prompt) : PromptController(screen)
{
    public override bool? Picked(Guid permanentId) => null;

    private readonly PickSet _picks = new(prompt.Options.Select(o => o.Id), prompt.Min, prompt.Max);
    private readonly string _verb = HandPick.Verb(prompt);

    public override void Enter() => Show();

    public override void Refresh() => Show();

    private void Show()
    {
        var k = _picks.Picked.Count;
        var count = prompt.Min == prompt.Max ? $"{prompt.Min}" : $"{prompt.Min} to {prompt.Max}";
        var what = _verb == "Discard" ? "to discard" : "";
        Cluster.Set(prompt.Text, $"Click {count} card{(prompt.Max == 1 ? "" : "s")} in your hand {what}. {k} chosen.".Replace("  ", " "),
            k == 0 ? (prompt.CanCancelCast ? null : OptionalChoice.Resolving(Vm.Resolving, View)) : "[b]Chosen:[/b] " + string.Join(", ", _picks.Picked.Select(NameOf)));
        if (_picks.CanConfirm)
            Cluster.SetPrimary((k == 0 ? OptionalChoice.None(prompt) : _verb == "Discard" ? $"Discard {k}" : $"Confirm {k}") + "  ·  Space",
                () => Submit(Intents.Choose(prompt, _picks.Picked)));
        else
            Cluster.SetPrimary(k < prompt.Min ? $"Choose {prompt.Min - k} more" : $"Choose at most {prompt.Max}", null);
        var clear = new SecondaryAction("Clear  ·  Esc", Clear, k > 0);
        if (prompt.CanCancelCast)
            Cluster.SetSecondary(clear, new SecondaryAction("Cancel", () => Submit(Intents.CancelCast())));
        else Cluster.SetSecondary(clear);
        if (_picks.CanConfirm) Cluster.Primary.CallDeferred(Control.MethodName.GrabFocus);
    }

    private void Clear()
    {
        foreach (var id in _picks.Picked.ToList()) _picks.Toggle(id);
        Show();
        Restyle();
    }

    public override void Cancel()
    {
        if (_picks.Picked.Count > 0 || !prompt.CanCancelCast) Clear();
        else Submit(Intents.CancelCast());
    }

    public override void CardClicked(CardNode node)
    {
        if (node.Card is not { } c || !_picks.Toggle(c.InstanceId)) return;
        Show();
        Restyle();
    }

    public override CardLook Look(CardView card, BoardZone zone, CardLook fallback) =>
        _picks.IsPicked(card.InstanceId) ? new CardLook(CardGlow.Chosen, false) : fallback;

    public override (string? Text, CardGlow Colour) Tag(CardView card, BoardZone zone) =>
        _picks.IsPicked(card.InstanceId) ? (_verb, CardGlow.Chosen) : (null, CardGlow.None);

    public override void DebugStage()
    {
        if (prompt.Options.Count > 0) _picks.Toggle(prompt.Options[0].Id);
        Show();
        Restyle();
    }
}
