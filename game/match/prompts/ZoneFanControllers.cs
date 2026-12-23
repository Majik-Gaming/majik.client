using Godot;
using Majik.Client.Presentation.Match;
using Majik.Client.Presentation.Prompts;
using Majik.Client.Ui.Board;
using Majik.Client.Ui.Interaction;
using Majik.Client.Ui.Layout;
using static Majik.Client.Game.Theme.UiKit;
using MatchScreen = Majik.Client.Game.Scenes.Match;
using V = Majik.Client.Game.Theme.NightglassTheme.V;

namespace Majik.Client.Game.Table.Prompts;

/// <summary>
/// The graveyard / exile fan of one prompt (#153): it opens by itself, holds the piles with a
/// candidate, and passes clicks to the prompt's controller, which keeps the selection. With the
/// board live beside it (<see cref="PromptReach.BoardStaysLive"/>) a click on a lit pile puts the
/// fan away and brings it back.
/// </summary>
public sealed class PromptFan(MatchScreen screen, PromptModel prompt, Action<Guid> picked)
{
    private FanView? _view;
    private Button? _confirm;

    /// <summary>Something outside the piles can be picked too: the board stays live.</summary>
    public bool Beside { get; } = PromptReach.BoardStaysLive(prompt);

    /// <summary>The player put the fan away to see the table.</summary>
    public bool Away { get; private set; }

    /// <summary>On screen now (not put away, nor replaced by a pile being browsed).</summary>
    public bool IsOpen => _view != null && screen.Fan == _view && !Away;

    private ZoneFanModel? Model => ZoneFan.For(prompt, screen.Vm.View);

    /// <summary>A click on <paramref name="pile"/>: true when it is one of this prompt's, which is
    /// then put away or brought back (the controller shows itself again).</summary>
    public bool Toggle(PileRef pile)
    {
        if (Model?.Piles.Contains(pile) != true) return false;
        // Browsing another pile: this click brings the prompt's own back.
        Away = !screen.IsBrowsing && !Away;
        if (Away) screen.CloseFan();
        else screen.CloseBrowse(refresh: false);
        return true;
    }

    /// <summary>Show or update the fan; <paramref name="chosen"/> are the controller's picks.</summary>
    public void Show(IReadOnlyList<Guid> chosen, string sub, params Button[] buttons)
    {
        _confirm = buttons.FirstOrDefault();
        if (Away || screen.IsBrowsing || Model is not { } model) return;
        var fan = screen.OpenFan(prompt);
        var fresh = fan != _view;
        if (fresh)
        {
            Unhook();
            _view = fan;
            fan.Picked += picked;
        }
        fan.Origin = screen.PileOrigin(model);
        fan.BesideArea = () => screen.BesideArea(prompt);
        // A refusal goes with the heading, else the line saying a spell or ability is resolving (#115).
        var rejection = screen.Rejection;
        var resolving = prompt.CanCancelCast ? null : OptionalChoice.Resolving(screen.Vm.Resolving, screen.Vm.View);
        var cards = model.Cards.Select(c => new FanCard(c.Key, c.Face(screen.Vm.Cards))).ToList();
        fan.Show(prompt, new FanData(model.Eyebrow, prompt.Text, sub, rejection ?? resolving, rejection != null, cards, model.Choosable)
        {
            Mode = Beside ? FanMode.Beside : FanMode.Pick,
            Groups = model.Groups.Select(g => new FanGroup(g.Cards.Count, g.Label)).ToList(),
            Deck = false,
        });
        fan.Mark(chosen);
        // Beside the board the action cluster has the buttons.
        if (Beside) return;
        fan.SetButtons(buttons);
        if (fresh) fan.FocusFan();
    }

    /// <summary>Space over a dimmed board: the fan's first button.</summary>
    public void Confirm()
    {
        if (_confirm is { Disabled: false } b && GodotObject.IsInstanceValid(b)) b.EmitSignal(BaseButton.SignalName.Pressed);
    }

    /// <summary>The prompt is over: the fan stays a moment in case the next pick is from the same piles.</summary>
    public void Release()
    {
        if (_view != null && GodotObject.IsInstanceValid(_view) && screen.Fan == _view) _view.Hold();
        Unhook();
    }

    private void Unhook()
    {
        if (_view != null && GodotObject.IsInstanceValid(_view)) _view.Picked -= picked;
        _view = null;
    }

    /// <summary>Gallery: pick a card as a click would.</summary>
    public void DebugPick(Guid id) => _view?.DebugSelect(id);

    /// <summary>The confirm button of a fan over a dimmed board, with its Space keycap.</summary>
    public static Button ConfirmButton(string label, bool enabled, Action onPressed)
    {
        var b = Button(label, V.Primary, onPressed);
        b.Disabled = !enabled;
        if (enabled) b.AddChild(new Keycap { Key = "Space" });
        return b;
    }
}

/// <summary>A card pick from a graveyard or exile (#153): one or several, in the zone fan; permanents
/// and players the same pick offers are clicked on the board.</summary>
public sealed class ZoneChoiceController : PromptController
{
    public override bool? Picked(Guid permanentId) =>
        _pick.IsPicked(permanentId) ? true : _pick.Eligible.Contains(permanentId) ? false : null;

    private readonly ChoicePrompt _prompt;
    private readonly PickSet _pick;
    private readonly PromptFan _fan;

    public ZoneChoiceController(MatchScreen screen, ChoicePrompt prompt) : base(screen)
    {
        _prompt = prompt;
        _pick = new PickSet(prompt.Options.Select(o => o.Id), prompt.Min, prompt.Max);
        _fan = new PromptFan(screen, prompt, Toggle);
    }

    public override bool OwnsFan => true;

    public override void Enter() => Show();

    public override void Refresh() => Show();

    public override void Exit() => _fan.Release();

    private string Label => _pick.Picked.Count == 0 && _prompt.Min == 0
        ? OptionalChoice.None(_prompt)
        : FanCopy.ChoiceConfirm(_pick.Picked.Select(NameOf).ToList(), _prompt.Min, _prompt.Max);

    private string Sub
    {
        get
        {
            if (_pick.Max > 1) return FanCopy.Counter(_pick.Picked.Count, _pick.Min, _pick.Max);
            return ZoneFan.For(_prompt, View) is { } m ? FanCopy.ZoneSub(m.ChoosableCount, m.Cards.Count) : "";
        }
    }

    private void Confirm() => Submit(Intents.Choose(_prompt, _pick.Picked));

    private void Show()
    {
        var cancel = OptionalChoice.CancelLabel(_prompt);
        if (_fan.Beside)
        {
            var where = _fan.Away ? "Open the lit pile to choose there." : "Choose on the table or in the cards below. The lit pile puts them away.";
            Cluster.Set(_prompt.Text, where, _pick.Max > 1 ? FanCopy.Counter(_pick.Picked.Count, _pick.Min, _pick.Max) : null);
            Cluster.SetPrimary(Label, _pick.CanConfirm ? Confirm : null);
            if (cancel != null) Cluster.SetSecondary(new SecondaryAction(cancel, () => Submit(Intents.CancelCast())));
            else Cluster.SetSecondary();
            _fan.Show(_pick.Picked, Sub);
            return;
        }
        Cluster.Set("Answer the question", "");
        Cluster.SetPrimary("Answer above", null);
        Cluster.SetSecondary();
        var buttons = new List<Button> { PromptFan.ConfirmButton(Label, _pick.CanConfirm, Confirm) };
        if (cancel != null) buttons.Add(ModalController.Tagged(Button(cancel, V.Secondary, () => Submit(Intents.CancelCast())), "cancel-cast"));
        _fan.Show(_pick.Picked, Sub, buttons.ToArray());
    }

    // The fan marks what was clicked; showing again puts the real selection back.
    private void Toggle(Guid id)
    {
        _pick.Toggle(id);
        Show();
        Restyle();
    }

    public override void Primary()
    {
        if (_fan.Beside) base.Primary();
        else _fan.Confirm();
    }

    public override void Cancel()
    {
        if (_prompt.CanCancelCast) Submit(Intents.CancelCast());
    }

    public override void CardClicked(CardNode node) =>
        Toggle(node.Zone == BoardZone.Stack ? node.Key : node.Card?.InstanceId ?? Guid.Empty);

    public override void PlayerClicked(Guid playerId) => Toggle(playerId);

    public override bool PlayerSelectable(Guid playerId) => _pick.Eligible.Contains(playerId);

    public override bool PlayerChosen(Guid playerId) => _pick.IsPicked(playerId);

    public override CardLook Look(CardView card, BoardZone zone, CardLook fallback) =>
        _pick.IsPicked(card.InstanceId) ? new CardLook(CardGlow.Chosen, false) : fallback;

    public override (IReadOnlyList<Guid> Ids, bool Choose) Pile(Guid ownerId, string zone) =>
        (PickHomes.InPile(_prompt, View, ownerId, zone), true);

    public override bool TogglePile(PileRef pile)
    {
        if (!_fan.Toggle(pile)) return false;
        Show();
        return true;
    }

    public override void DebugStage()
    {
        foreach (var c in ZoneFan.PileCandidates(_prompt).Take(Math.Max(1, _pick.Max))) _fan.DebugPick(c.InstanceId);
    }
}
