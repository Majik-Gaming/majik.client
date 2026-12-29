using Godot;
using Majik.Client.Game.Theme;
using Majik.Client.Game.Ui;
using Majik.Client.Presentation.Cards;
using Majik.Client.Presentation.Match;
using Majik.Client.Presentation.Prompts;
using Majik.Client.Ui.Board;
using Majik.Client.Ui.Interaction;
using Majik.Client.Ui.Layout;
using Majik.Core.Api.Dtos;
using static Majik.Client.Game.Theme.UiKit;
using MatchScreen = Majik.Client.Game.Scenes.Match;
using V = Majik.Client.Game.Theme.NightglassTheme.V;

namespace Majik.Client.Game.Table.Prompts;

/// <summary>A card shown inside a modal: a <see cref="CardNode"/> at a fixed size, clickable.</summary>
public partial class CardTile : Control
{
    private readonly CardNode _card = new();

    public CardTile(CardFace face, Vector2 size, Action? onClick = null, Action<CardFace>? onHover = null)
    {
        CustomMinimumSize = size + new Vector2(0, 26);
        MouseFilter = MouseFilterEnum.Ignore;
        AddChild(_card);
        _card.Zone = BoardZone.Modal;
        _card.KeyboardFocusable = onClick != null;
        _card.SetFace(face);
        _card.MoveTo(new Placement(new Box(0, 0, size.X, size.Y), 0, 0), false);
        _card.Clicked += (_, b) => { if (b == MouseButton.Left) onClick?.Invoke(); };
        // #149: hover or keyboard focus shows the large preview beside the card (the modal's own).
        _card.Hovered += (_, inside) =>
        {
            if (inside) onHover?.Invoke(face);
            Shell()?.ShowPreview(inside ? face : null, _card, Key());
        };
        _face = face;
        // A card the engine refuses (#52): grey and tagged, here as in the hand.
        _refusedTag = RefusedCard.ModalTag(face);
        _card.SetRefused(_refusedTag != null);
        if (_refusedTag != null) _card.SetBadges(_refusedTag, CardGlow.None, null);
        Ready += () => GetTree().ProcessFrame += RestorePreview;
        if (onClick == null) _card.MouseDefaultCursorShape = CursorShape.Arrow;
    }

    public void FocusCard() => _card.CallDeferred(Control.MethodName.GrabFocus);

    private readonly CardFace _face;
    private readonly string? _refusedTag;

    // What a rebuild of the modal's body keeps: this tile's answer tag, else its card's name.
    private string Key() => HasMeta(ModalController.AnswerMeta) ? GetMeta(ModalController.AnswerMeta).AsString() : _face.Name;

    // The modal was rebuilt while this card's preview showed (a click toggled a pick): show it again once the
    // new tile is laid out, when the pointer is still on it, or the keyboard focus (which shows it itself).
    private void RestorePreview()
    {
        GetTree().ProcessFrame -= RestorePreview;
        if (!IsInsideTree() || Shell() is not { RestoreKey: { } key } shell || key != Key()) return;
        if (shell.PreviewPinned || GetGlobalRect().HasPoint(GetViewport().GetMousePosition())) shell.ShowPreview(_face, _card, key, shell.PreviewPinned);
    }

    private ModalShell? Shell()
    {
        for (var n = GetParent(); n != null; n = n.GetParent())
            if (n is ModalShell shell) return shell;
        return null;
    }

    /// <summary>Gallery: act as if the pointer were over this card.</summary>
    public void DebugHover() => Shell()?.ShowPreview(_card.Face, _card, Key(), pinned: true);

    public void SetLook(CardGlow glow, bool dim, string? tag = null)
    {
        _card.SetLook(glow, dim);
        // The prompt's own tag ("Bottom") wins; a refused card keeps its tag otherwise.
        if (tag != null) _card.SetBadges(tag, glow, null);
        else _card.SetBadges(_refusedTag, CardGlow.None, null);
    }
}

/// <summary>Base for the modal patterns: one <see cref="ModalShell"/> over the board, rebuilt on change.</summary>
public abstract class ModalController : PromptController
{
    public override bool? Picked(Guid permanentId) => null;

    protected ModalController(MatchScreen screen, PromptModel prompt) : base(screen) => Prompt = prompt;

    protected PromptModel Prompt { get; }
    protected ModalShell? Shell { get; private set; }
    protected ICardInfoService Cards => Vm.Cards;
    protected Vector2 TileSize { get; set; } = Tokens.CardModal;

    public override void Enter()
    {
        Shell = new ModalShell();
        Screen.ModalLayer.AddChild(Shell);
        // The question lives only in the modal; the status area stays short and neutral.
        Cluster.Set("Answer the question", "");
        Cluster.SetPrimary("Answer above", null);
        Cluster.SetSecondary();
        Rebuild();
        Shell.FocusFirstButton();
    }

    public override void Exit()
    {
        Shell?.Close();
        Shell = null;
    }

    public override void Refresh() => Rebuild();

    protected void Rebuild()
    {
        if (Shell == null) return;
        var focus = Shell.FocusIndex();
        Shell.ClearBody();
        Shell.ClearButtons();
        Build(Shell);
        // #115: while a spell or ability resolves, say so above the choice: its answer cannot take
        // the cast or activation back (the question modal says it in its own heading).
        if (this is not QuestionController && ResolvingLine is { } resolving)
        {
            var line = Label(resolving, V.Muted, HorizontalAlignment.Center, wrap: true);
            Shell.Body.AddChild(line);
            Shell.Body.MoveChild(line, 0);
        }
        // CR 601.2: at a casting step the cast can be taken back (the card returns to hand). Only
        // there: a choice during resolution has no Cancel and no Esc (#115).
        if (OptionalChoice.CancelLabel(Prompt) is { } cancel)
            Tagged(Shell.AddButton(cancel, V.Secondary, () => Submit(Intents.CancelCast())), "cancel-cast");
        // Next to the buttons the player just pressed; the selection is kept for a retry.
        if (Screen.Rejection is { } r) Shell.Body.AddChild(Label(r, V.Warning, HorizontalAlignment.Center, wrap: true));
        Shell.EnsureFocus(focus);
    }

    protected abstract void Build(ModalShell shell);

    /// <summary>"Your Grist, the Hunger Tide ability is resolving. ..." while the engine resolves
    /// something and this prompt cannot take a cast back; else null.</summary>
    protected string? ResolvingLine => Prompt.CanCancelCast ? null : OptionalChoice.Resolving(Vm.Resolving, View);

    /// <summary>The confirm button of a choice: "Choose none" / "Discard none" while nothing is
    /// picked in an "up to" choice, else <paramref name="label"/>.</summary>
    protected static string ConfirmLabel(ChoicePrompt c, int picked, string label = "Confirm") =>
        picked == 0 && c.Min == 0 ? OptionalChoice.None(c) : label;

    /// <summary>Esc takes the cast back when the engine offers it.</summary>
    public override void Cancel()
    {
        if (Prompt.CanCancelCast) Submit(Intents.CancelCast());
    }

    public override void Primary()
    {
        if (Shell == null) return;
        // Space presses the modal's main (first enabled primary) button.
        foreach (var b in Shell.FindChildren("*", nameof(Button), true, false).OfType<Button>())
            if (b.ThemeTypeVariation == V.Primary && !b.Disabled && !b.IsQueuedForDeletion())
            {
                b.EmitSignal(BaseButton.SignalName.Pressed);
                return;
            }
    }

    /// <summary>A "-" or "+" of a stepper, tagged for the debug UI driver.</summary>
    protected static Button StepButton(string text, string tip, Action pressed, string tag)
    {
        var button = Button(text, V.NumberStep, pressed, Tokens.NumberStepHeight)
            .MinSize(Tokens.NumberStepWidth, Tokens.NumberStepHeight).Tip(tip);
        return Tagged(button, tag);
    }

    protected CardTile Tile(CardSnapshotDto card, Action? onClick) =>
        Tagged(new CardTile(CardFace.FromName(card.Name, Cards, card.Power, card.Toughness), TileSize, onClick), card.InstanceId.ToString());

    protected CardTile Tile(CardView card, Action? onClick) => Tagged(new CardTile(CardFace.From(card, Cards), TileSize, onClick), card.InstanceId.ToString());

    /// <summary>What a control answers (an id, "mode:2", "up:1"...), for the debug UI driver
    /// (debug/UiDriver), which finds the on-screen control for the answer it was told to give.</summary>
    public const string AnswerMeta = "answer";

    public static T Tagged<T>(T control, string answer) where T : Control
    {
        control.SetMeta(AnswerMeta, answer);
        return control;
    }

    /// <summary>The glass panel's content margin on each side (theme/NightglassTheme, V.Glass).</summary>
    protected const float SheetPanelPadding = 28;

    /// <summary>A wrapping row of cards that scrolls when long. Its height holds every line the
    /// tiles wrap to (<see cref="CardRowFit"/>), up to a cap past which it scrolls.</summary>
    internal static Control CardRow(IEnumerable<Control> tiles, float maxWidth = 1200)
    {
        var flow = new HFlowContainer { Alignment = FlowContainer.AlignmentMode.Center };
        flow.AddThemeConstantOverride("h_separation", (int)CardRowFit.Gap);
        flow.AddThemeConstantOverride("v_separation", 10);
        foreach (var t in tiles) flow.AddChild(t);
        var scroll = new ScrollContainer { HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled };
        var first = flow.GetChildCount() > 0 ? flow.GetChild(0) as Control : null;
        var rowHeight = first != null ? first.CustomMinimumSize.Y + 41 : 250;
        var width = maxWidth > 1320 ? maxWidth : Mathf.Min(maxWidth, 1320);
        var lines = CardRowFit.Lines(flow.GetChildCount(), width, first?.CustomMinimumSize.X ?? 0);
        scroll.CustomMinimumSize = new Vector2(width, Mathf.Min(Mathf.Max(560, rowHeight + 44), 44 + rowHeight * lines));
        flow.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
        // Room for the glows, which a scroll container would otherwise clip.
        var pad = Margin(flow, (int)(CardRowFit.Pad / 2), 22, (int)(CardRowFit.Pad / 2), 22);
        pad.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
        scroll.AddChild(pad);
        return scroll;
    }
}

/// <summary>Modal pattern 1: a row of cards plus buttons (mulligan, bottom cards,
/// reveal-and-choose, card choices).</summary>
public sealed class CardRowController(MatchScreen screen, PromptModel prompt) : ModalController(screen, prompt)
{
    private PickSet? _picks;
    private Guid? _one;

    protected override void Build(ModalShell shell)
    {
        shell.PanelWidth = 1250;
        switch (Prompt)
        {
            case MulliganPrompt:
                // Board E's opening hand: a full sheet with the hand large.
                shell.Sheet = true;
                {
                    // The whole hand on one line: the sheet widens to the window for it, and the
                    // cards shrink (keeping their shape) only when the window is still too narrow.
                    var count = View.You.Hand.Count;
                    var rowRoom = shell.GetViewportRect().Size.X - 48 - 2 * SheetPanelPadding;
                    var rowWidth = Mathf.Min(rowRoom, CardRowFit.OneLineWidth(count, Tokens.CardMulligan.X));
                    rowWidth = Mathf.Max(rowWidth, shell.PanelWidth - 2 * SheetPanelPadding);
                    var w = CardRowFit.OneLineTileWidth(rowWidth, count, Tokens.CardMulligan.X, Tokens.CardModalSmall.X);
                    TileSize = new Vector2(w, Mathf.Round(w * Tokens.CardMulligan.Y / Tokens.CardMulligan.X));
                    shell.PanelWidth = rowWidth + 2 * SheetPanelPadding;
                    shell.Set("Opening hand", "Keep this hand?", $"{count} cards. A mulligan shuffles it away and draws a new hand; you then put cards on the bottom.");
                    shell.Body.AddChild(CardRow(View.You.Hand.Select(c => (Control)Tile(c, null)), rowWidth));
                }
                shell.AddButton("Keep hand", V.Primary, () => Submit(Intents.Keep()));
                shell.AddButton("Mulligan", V.Secondary, () => Submit(Intents.Mulligan()));
                break;

            case BottomCardsPrompt b:
                _picks ??= new PickSet(View.You.Hand.Select(c => c.InstanceId), b.Count, b.Count);
                shell.Set("Mulligan", b.Text, $"Click {b.Count} card{(b.Count == 1 ? "" : "s")} to put on the bottom. {_picks.Picked.Count} of {b.Count} chosen.");
                shell.Body.AddChild(CardRow(View.You.Hand.Select(c =>
                {
                    var t = Tile(c, () => { if (_picks.Toggle(c.InstanceId)) Rebuild(); });
                    t.SetLook(_picks.IsPicked(c.InstanceId) ? CardGlow.Chosen : CardGlow.Selectable, false, _picks.IsPicked(c.InstanceId) ? "Bottom" : null);
                    return (Control)t;
                })));
                shell.AddButton("Put on bottom", V.Primary, () => Submit(Intents.PutOnBottom(_picks.Picked))).Disabled = !_picks.CanConfirm;
                break;

            case RevealPrompt r:
                // A look folded into this question (no notice of its own): it says it is a look, not a reveal.
                var look = Vm.FoldedLook;
                shell.Set(look != null ? RevealCopy.Eyebrow(look) : "Revealed",
                    look != null ? RevealCopy.Question(look, Vm.ViewerId, id => View.OtherName(id)) : r.Text, r.EligibleIds.Count == 0 ? "None of these can be chosen." : "Choose one of the outlined cards.");
                shell.Body.AddChild(CardRow(r.Revealed.Select(c =>
                {
                    var ok = r.EligibleIds.Contains(c.InstanceId);
                    var t = Tile(c, ok ? () => { _one = c.InstanceId; Rebuild(); } : null);
                    t.SetLook(_one == c.InstanceId ? CardGlow.Chosen : ok ? CardGlow.Selectable : CardGlow.None, !ok);
                    return (Control)t;
                })));
                shell.AddButton(_one is Guid rg ? $"Take {r.Revealed.First(c => c.InstanceId == rg).Name}" : "Choose a card", V.Primary,
                    () => Submit(Intents.Reveal(_one))).Disabled = _one == null;
                if (r.CanDecline) shell.AddButton(OptionalChoice.TakeNothing, V.Secondary, () => Submit(Intents.Reveal(null)));
                break;

            case ChoicePrompt c:
                _picks ??= new PickSet(c.Options.Select(o => o.Id), c.Min, c.Max);
                shell.Set("Choose", c.Text, c.Min == c.Max ? $"Choose {c.Min}. {_picks.Picked.Count} chosen." : $"Choose {c.Min} to {c.Max}. {_picks.Picked.Count} chosen.");
                shell.Body.AddChild(CardRow(c.Options.Select(o =>
                {
                    var card = c.Cards.First(x => x.InstanceId == o.Id);
                    var t = Tile(card, () => { if (_picks.Toggle(o.Id)) Rebuild(); });
                    t.SetLook(_picks.IsPicked(o.Id) ? CardGlow.Chosen : CardGlow.Selectable, false);
                    return (Control)t;
                })));
                shell.AddButton(ConfirmLabel(c, _picks.Picked.Count), V.Primary, () => Submit(Intents.Choose(c, _picks.Picked))).Disabled = !_picks.CanConfirm;
                break;
        }
    }

    public override void DebugStage()
    {
        switch (Prompt)
        {
            case BottomCardsPrompt when _picks != null && View.You.Hand.Count > 0:
                _picks.Toggle(View.You.Hand[0].InstanceId);
                break;
        }
        Rebuild();
    }
}

/// <summary>Modal pattern 2: sort cards into two piles (scry, surveil, split into piles).</summary>
public sealed class PilesController : ModalController
{
    private readonly PileSort _sort;
    private readonly IReadOnlyList<CardSnapshotDto> _cards;
    private readonly string _one, _two, _eyebrow;

    public PilesController(MatchScreen screen, PromptModel prompt) : base(screen, prompt)
    {
        (_cards, _eyebrow, _one, _two) = prompt switch
        {
            ScryPrompt s => (s.Cards, "Scry", "Top of library", "Bottom of library"),
            SurveilPrompt s => (s.Cards, "Surveil", "Top of library", "Graveyard"),
            ChoicePrompt c => (c.Cards.Count > 0 ? c.Cards : [], "Split into piles", "Pile one", "Pile two"),
            _ => ([], "", "", ""),
        };
        var ids = prompt is ChoicePrompt cp ? cp.Options.Select(o => o.Id) : _cards.Select(c => c.InstanceId);
        _sort = new PileSort(ids);
    }

    private string LabelOf(Guid id) =>
        _cards.FirstOrDefault(c => c.InstanceId == id)?.Name
        ?? (Prompt as ChoicePrompt)?.Options.FirstOrDefault(o => o.Id == id)?.Label ?? "?";

    protected override void Build(ModalShell shell)
    {
        shell.PanelWidth = 980;
        shell.Set(_eyebrow, Prompt.Text, Prompt is ChoicePrompt
            ? "Click a card to move it to the other pile."
            : "Click a card to move it to the other pile. In the top pile, the leftmost card ends up on top; use Earlier to move a card up.");
        Control Pile(string title, IReadOnlyList<Guid> ids, bool first)
        {
            var tiles = ids.Select((id, i) =>
            {
                var card = _cards.FirstOrDefault(c => c.InstanceId == id);
                var face = card != null ? CardFace.FromName(card.Name, Cards, card.Power, card.Toughness) : CardFace.FromName(LabelOf(id), Cards);
                var t = Tagged(new CardTile(face, Tokens.CardModalSmall, () => { _sort.Move(id); Rebuild(); }), id.ToString());
                t.SetLook(first ? CardGlow.Selectable : CardGlow.None, false, first && Prompt is not ChoicePrompt ? (i == 0 ? "Top" : $"{i + 1}") : null);
                var box = VBox(4, t);
                if (first && i > 0 && Prompt is not ChoicePrompt)
                    box.AddChild(Tagged(Button("Earlier", V.ChipSmall, () => { _sort.Earlier(id); Rebuild(); }).Tip($"Put {face.Name} above the card before it"), $"earlier:{id}"));
                return (Control)box;
            }).ToList();
            var row = new HFlowContainer { CustomMinimumSize = new Vector2(440, 200) };
            row.AddThemeConstantOverride("h_separation", 10);
            foreach (var t in tiles) row.AddChild(t);
            if (tiles.Count == 0) row.AddChild(Label("Empty", V.Muted));
            var panel = Panel(V.Well, VBox(8, Label($"{title}  ({ids.Count})", V.Eyebrow), row));
            panel.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
            return panel;
        }
        shell.Body.AddChild(HBox(16, Pile(_one, _sort.PileOne, true), Pile(_two, _sort.PileTwo, false)));
        shell.AddButton("Done", V.Primary, () => Submit(Prompt switch
        {
            ScryPrompt => _sort.Scry(),
            SurveilPrompt => _sort.Surveil(),
            _ => _sort.Split((ChoicePrompt)Prompt),
        }));
    }

    public override void DebugStage()
    {
        if (_sort.PileOne.Count > 1) _sort.Move(_sort.PileOne[^1]);
        Rebuild();
    }
}

/// <summary>Modal pattern 3: a list (modes, trigger order, ordered picks, other choices).</summary>
public sealed class ListController : ModalController
{
    internal const string OrderItemMeta = "order_item";
    private readonly OrderList? _order;
    private readonly PickSet? _picks;
    private readonly List<Guid> _ordered = new();

    public ListController(MatchScreen screen, PromptModel prompt) : base(screen, prompt)
    {
        switch (prompt)
        {
            case OrderTriggersPrompt t:
                _order = new OrderList(t.Triggers.Select(x => x.TriggerId));
                break;
            case ChoicePrompt { IsOrderAll: true } c:
                _order = new OrderList(c.Options.Select(o => o.Id));
                break;
            case ChoicePrompt c:
                _picks = new PickSet(c.Options.Select(o => o.Id), c.Min, c.Max);
                break;
        }
    }

    private bool OrderedPick => Prompt is ChoicePrompt c && string.Equals(c.Kind, "OrderedPickN", StringComparison.OrdinalIgnoreCase);

    private string LabelOf(Guid id) => Prompt switch
    {
        OrderTriggersPrompt t => t.Triggers.First(x => x.TriggerId == id) is var x ? $"{x.SourceName}: {x.Text}" : "?",
        ChoicePrompt c => c.Options.First(o => o.Id == id).Label,
        _ => "?",
    };

    protected override void Build(ModalShell shell)
    {
        shell.PanelWidth = 720;
        var list = VBox(8);
        switch (Prompt)
        {
            case ModePrompt m:
                shell.Set("Choose a mode", m.Text, "Click the mode you want.");
                // CR 700.2: a mode the engine marks unchoosable is shown, disabled, with its reason.
                foreach (var mode in m.Modes)
                    list.AddChild(Tagged(new RichRow(mode.Text, () => Submit(Intents.ChooseMode(mode)),
                        mode.IsChoosable ? null : mode.UnavailableReason ?? "This mode can't be chosen now.", 52) { Disabled = !mode.IsChoosable }, $"mode:{mode.Index}"));
                break;

            case OrderTriggersPrompt or ChoicePrompt { IsOrderAll: true }:
                shell.Set("Order", Prompt.Text, Prompt is OrderTriggersPrompt
                    ? "The first one goes on the stack first, so it resolves last (CR 603.3b)."
                    : "Put every item in the order you want, first at the top.");
                for (var i = 0; i < _order!.Items.Count; i++)
                {
                    var index = i;
                    var row = HBox(8,
                        Label($"{i + 1}.", V.Heading).MinSize(34, 0),
                        Label(LabelOf(_order.Items[i]), null, wrap: true).Expand(true, false),
                        Tagged(Button("Up", V.ChipSmall, () => { _order.MoveUp(index); Rebuild(); }), $"up:{i}"),
                        Button("Down", V.ChipSmall, () => { _order.MoveDown(index); Rebuild(); }));
                    ((Button)row.GetChild(2)).Disabled = i == 0;
                    ((Button)row.GetChild(3)).Disabled = i == _order.Items.Count - 1;
                    var item = Panel(V.Info, row);
                    item.SetMeta(OrderItemMeta, _order.Items[i].ToString());
                    list.AddChild(item);
                }
                shell.AddButton("Confirm order", V.Primary, () => Submit(Prompt is OrderTriggersPrompt
                    ? Intents.OrderTriggers(_order.Items)
                    : Intents.Choose((ChoicePrompt)Prompt, _order.Items)));
                break;

            case ChoicePrompt c:
                var picked = OrderedPick ? (IReadOnlyList<Guid>)_ordered : _picks!.Picked;
                if (c.IsModes)
                    // CR 700.2d: each mode at most once; the count comes from the printed pick words.
                    shell.Set("Choose modes", c.Text, $"{picked.Count} chosen{(c.Min == c.Max ? $" of {c.Max}" : $", up to {c.Max}")}. Each mode can be chosen once.");
                else
                    shell.Set("Choose", c.Text, (c.Min == c.Max ? $"Choose {c.Min}" : $"Choose {c.Min} to {c.Max}")
                        + (OrderedPick ? ", in order" : "") + $". {picked.Count} chosen.");
                foreach (var o in c.Options)
                {
                    var at = OrderedPick ? _ordered.IndexOf(o.Id) : -1;
                    var unavailable = c.Unavailable(o.Id);
                    var b = new RichRow((at >= 0 ? $"{at + 1}.  " : "") + o.Label, () =>
                    {
                        if (OrderedPick)
                        {
                            if (!_ordered.Remove(o.Id) && _ordered.Count < c.Max) _ordered.Add(o.Id);
                        }
                        else _picks!.Toggle(o.Id);
                        Rebuild();
                    }, unavailable);
                    b.ToggleMode = true;
                    Tagged(b, o.Id.ToString());
                    b.SetPressedNoSignal(OrderedPick ? at >= 0 : _picks!.IsPicked(o.Id));
                    // Full: the rest are disabled until one is taken back.
                    if (!OrderedPick && c.Max > 1 && !_picks!.IsPicked(o.Id) && _picks.Picked.Count >= c.Max) b.Disabled = true;
                    if (unavailable != null) b.Disabled = true;
                    list.AddChild(b);
                }
                var ok = OrderedPick ? _ordered.Count >= c.Min && _ordered.Count <= c.Max : _picks!.CanConfirm;
                shell.AddButton(ConfirmLabel(c, picked.Count), V.Primary, () => Submit(Intents.Choose(c, OrderedPick ? _ordered : _picks!.Picked))).Disabled = !ok;
                break;
        }
        var scroll = new ScrollContainer { HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled, CustomMinimumSize = new Vector2(660, Mathf.Min(460, 78 * Mathf.Max(1, list.GetChildCount()))) };
        list.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
        scroll.AddChild(list);
        shell.Body.AddChild(scroll);
    }

    public override void DebugStage()
    {
        if (_order is { Items.Count: > 1 }) _order.MoveDown(0);
        // Modes: one chosen, so "choose two" shows Confirm disabled.
        if (Prompt is ChoicePrompt { IsModes: true } c && _picks != null)
            _picks.Toggle(c.Options[0].Id);
        Rebuild();
    }
}

/// <summary>Number entry for X or a damage division.</summary>
public sealed class NumberController : ModalController
{
    private readonly NumberEntry? _x;
    private readonly DamageSplit? _split;
    private ScrollContainer? _damageRowsScroll;

    public NumberController(MatchScreen screen, PromptModel prompt) : base(screen, prompt)
    {
        if (prompt is ChooseXPrompt x) _x = new NumberEntry(x.Min, x.Max);
        if (prompt is DamageDivisionPrompt d) _split = new DamageSplit(d);
    }

    protected override void Build(ModalShell shell)
    {
        shell.PanelWidth = Tokens.NumberModalWidth;
        if (_x != null)
        {
            var p = (ChooseXPrompt)Prompt;
            // The spell being cast says what X is (mana, or life for Toxic Deluge).
            var casting = View.Stack.FirstOrDefault(s => s.IsBeingCast && s.ControllerId == View.ViewerId)?.Description;
            var rules = casting is null ? null : Cards.PrintedSpell(casting)?.OracleText;
            var (text, info) = XCopy.For(p.Text, p.Max, casting, rules, View.You.Life);
            shell.Set("Choose X", text, info);
            var minus = StepButton("-", "One less", () => { _x.Decrease(); Rebuild(); }, "minus");
            var plus = StepButton("+", "One more", () => { _x.Increase(); Rebuild(); }, "plus");
            minus.Disabled = _x.Value <= _x.Min;
            plus.Disabled = _x.Max is int m && _x.Value >= m;
            var value = Tagged(Label(_x.Value.ToString(), V.NumeralBig, HorizontalAlignment.Center)
                .MinSize(Tokens.NumberValueWidth, 0), "value");
            var stepper = HBox(Tokens.NumberStepGap, minus, value, plus);
            stepper.Alignment = BoxContainer.AlignmentMode.Center;
            shell.Body.AddChild(stepper);
            shell.AddButton($"X = {_x.Value}", V.Primary, () => Submit(Intents.ChooseX(_x.Value)));
        }
        else if (_split != null) BuildDamage(shell, _split);
    }

    private void BuildDamage(ModalShell shell, DamageSplit split)
    {
        var prompt = split.Prompt;
        var spell = prompt.Raw.DamageDivisionView is { Combat: false } && !string.IsNullOrWhiteSpace(prompt.Raw.Label);
        var allRequireOne = prompt.Targets.All(t => t.MinimumAmount == 1);
        var minimum = allRequireOne ? "At least 1 to each. " : "";
        var rows = VBox(Tokens.DamageRowGap).Expand();
        var editors = new List<(LineEdit Amount, Button Minus, Button Plus)>();
        var valid = new bool[prompt.Targets.Count];
        var confirm = shell.AddButton("Deal damage", V.Primary, () =>
        {
            if (CanSubmit()) _ = Vm.Submit(split.Command(), prompt);
        });
        for (var i = 0; i < prompt.Targets.Count; i++)
        {
            var index = i;
            var target = prompt.Targets[i];
            var tag = $":{target.TargetId}";
            var name = Label(target.Name, V.Heading, wrap: true).Expand();
            Control recipient = !allRequireOne && target.MinimumAmount > 0
                ? VBox(Tokens.DamageMinimumGap, name, Label($"Minimum {target.MinimumAmount}", V.Muted)).Expand()
                : name;
            var field = Tagged(new LineEdit
            {
                Text = split.Amounts[i].ToString(),
                Alignment = HorizontalAlignment.Center,
                SelectAllOnFocus = true,
                TooltipText = $"Damage to {target.Name} (minimum {target.MinimumAmount})",
            }.MinSize(Tokens.DamageAmountWidth, Tokens.NumberStepHeight), "value" + tag);
            var minus = StepButton("-", "One less", () => Step(index, split.Decrease), "minus" + tag);
            var plus = StepButton("+", "One more", () => Step(index, split.Increase), "plus" + tag);
            editors.Add((field, minus, plus));
            valid[i] = true;
            field.TextChanged += text =>
            {
                valid[index] = int.TryParse(text, out var amount) && split.TrySetAmount(index, amount);
                UpdateControls();
            };
            rows.AddChild(Panel(V.Info, HBox(Tokens.DamageRowGap, recipient, HBox(Tokens.NumberStepGap, minus, field, plus))));
        }
        UpdateControls();

        var previousScroll = _damageRowsScroll?.ScrollVertical ?? 0;
        _damageRowsScroll = shell.SetScrollableBody(rows, footerGap: 0, maxHeight: Tokens.DamageRowsScrollHeight);
        _damageRowsScroll.SetDeferred(ScrollContainer.PropertyName.ScrollVertical, previousScroll);

        bool CanSubmit() => split.CanConfirm && valid.All(value => value);

        void Step(int index, Func<int, bool> adjust)
        {
            if (!adjust(index)) return;
            editors[index].Amount.Text = split.Amounts[index].ToString();
            valid[index] = true;
            UpdateControls();
        }

        void UpdateControls()
        {
            var unassigned = split.Remaining;
            for (var i = 0; i < editors.Count; i++)
            {
                editors[i].Minus.Disabled = !split.CanDecrease(i);
                editors[i].Plus.Disabled = unassigned <= 0;
            }
            var remaining = unassigned < 0 ? $"Remove {-unassigned} damage." : $"{unassigned} left to assign.";
            if (valid.Any(value => !value)) remaining += " Enter a whole number within the allowed range.";
            shell.Set(spell ? prompt.SourceCardName : "Divide damage", prompt.Text, minimum + remaining);
            confirm.Disabled = !CanSubmit();
        }
    }
}

/// <summary>Which floating mana pays (CR 601.2h): one stepper for each kind of mana, the engine's
/// own choice filled in, so "Pay" (Space) pays what auto-pay would. The words and the matching are
/// <see cref="FloatingManaPick"/>'s; the engine judges the answer.</summary>
public sealed class FloatingManaController(MatchScreen screen, PayManaPrompt prompt) : ModalController(screen, prompt)
{
    private readonly FloatingManaPick _pick = new(prompt);
    private ScrollContainer? _scroll;

    protected override void Build(ModalShell shell)
    {
        shell.PanelWidth = Tokens.ManaPickModalWidth;
        shell.Set(_pick.Eyebrow, _pick.Title);
        shell.Body.AddChild(PipLine(_pick.CostLine));
        if (prompt.CanAutoPay && ManaPick.PreferenceLine(prompt.Preference) is { } preference)
            shell.Body.AddChild(PipLine(preference));
        var rowsIndex = shell.Body.GetChildCount();
        var rows = VBox(Tokens.DamageRowGap).Expand();
        var editors = new List<(Label Value, Button Minus, Button Plus)>();
        var left = PipLine(_pick.LeftLine);
        for (var i = 0; i < _pick.Rows.Count; i++)
        {
            var index = i;
            var row = _pick.Rows[i];
            var words = VBox(Tokens.DamageMinimumGap, Label(row.Name, V.Heading, wrap: true)).Expand();
            if (row.Detail != null) words.AddChild(Label(row.Detail, V.Muted, wrap: true));
            var value = Tagged(Label("", V.Heading, HorizontalAlignment.Center).MinSize(Tokens.NumberValueWidth, 0), $"value:{i}");
            var minus = StepButton("-", "One less", () => Step(index, _pick.Minus), $"minus:{i}");
            var plus = StepButton("+", "One more", () => Step(index, _pick.Plus), $"plus:{i}");
            var symbol = PipLine(row.Mana, Tokens.ManaPickPip);
            symbol.CustomMinimumSize = new Vector2(Tokens.ManaPickSymbolWidth, 0);
            symbol.SizeFlagsVertical = Control.SizeFlags.ShrinkCenter;
            editors.Add((value, minus, plus));
            rows.AddChild(Panel(V.Info, HBox(Tokens.DamageRowGap, symbol, words, HBox(Tokens.NumberStepGap, minus, value, plus))));
        }
        var previousScroll = _scroll?.ScrollVertical ?? 0;
        shell.Body.AddChild(left);
        UpdateRows();
        _scroll = shell.SetScrollableBody(rows, footerGap: 0, maxHeight: Tokens.DamageRowsScrollHeight);
        // The rows sit between the payment summary and what is left.
        shell.Body.MoveChild(_scroll.GetParent(), rowsIndex);
        _scroll.SetDeferred(ScrollContainer.PropertyName.ScrollVertical, previousScroll);
        shell.AddButton("Pay  ·  Space", V.Primary, () => Submit(_pick.Command()));

        void Step(int index, Func<int, bool> press)
        {
            if (press(index)) UpdateRows();
        }

        void UpdateRows()
        {
            for (var i = 0; i < editors.Count; i++)
            {
                editors[i].Value.Text = $"{_pick.Spent(i)} of {_pick.Rows[i].Total}";
                editors[i].Minus.Disabled = !_pick.CanMinus(i);
                editors[i].Plus.Disabled = !_pick.CanPlus(i);
            }
            left.Text = Centred(_pick.LeftLine);
        }
    }

    private static string Centred(string text, int pip = Tokens.LogPip) => $"[center]{ManaBbcode.Pips(text.Replace("[", "[lb]"), pip)}[/center]";

    /// <summary>A line of words and mana symbols.</summary>
    private static RichTextLabel PipLine(string text, int pip = Tokens.LogPip) => new()
    {
        BbcodeEnabled = true,
        FitContent = true,
        ScrollActive = false,
        MouseFilter = Control.MouseFilterEnum.Ignore,
        Text = Centred(text, pip),
    };
}

/// <summary>A yes/no question. Each answer says what it does ("Sacrifice a creature" / "Don't
/// sacrifice", <see cref="OptionalChoice.Answers"/>), and while a spell or ability resolves the
/// eyebrow and the line under the question say so: answering no is not a cancel (#115, CR 608.2).</summary>
public sealed class QuestionController(MatchScreen screen, PromptModel prompt) : ModalController(screen, prompt)
{
    private bool _always;

    public override void Enter()
    {
        // "Always choose this": no window, one answer through the normal submit.
        if (Screen.Always.For(Prompt) is { } remembered)
        {
            Cluster.Set("Answering for you", remembered.LogLine);
            Cluster.SetPrimary("Waiting", null);
            Cluster.SetSecondary();
            AnswerForYou();
            return;
        }
        base.Enter();
    }

    // Switched off while it waited for an earlier answer: ask.
    private void AnswerForYou()
    {
        if (Screen.Always.Answer(Vm, Prompt) == AutoAnswer.Ask) base.Enter();
    }

    public override void Refresh()
    {
        if (Shell != null) base.Refresh();
        // The engine refused the answer given for you: ask after all.
        else if (Vm.LastRejection != null) base.Enter();
        // It could not be sent while an earlier answer was in flight (an online game).
        else AnswerForYou();
    }

    private void Answer(YesNoPrompt question, bool yes)
    {
        if (Vm.IsSubmitting) return;
        if (_always) Screen.Always.Remember(question, yes);
        Submit(Intents.YesNo(yes));
    }

    protected override void Build(ModalShell shell)
    {
        shell.PanelWidth = 620;
        if (OptionalChoice.AnswersOf(Prompt) is not { } answers) return;
        var (yes, no) = answers;
        var resolving = Prompt.CanCancelCast ? null : Vm.Resolving;
        switch (Prompt)
        {
            case YesNoPrompt q:
                shell.Set(OptionalChoice.Eyebrow(q.SourceCardName, resolving), q.Question, ResolvingLine ?? "");
                if (q.SourceCardName is { Length: > 0 } src)
                    shell.Body.AddChild(Centred(new CardTile(CardFace.FromName(src, Cards), Tokens.CardModal)));
                if (q.AbilityKey != null) shell.Body.AddChild(Centred(AlwaysBox()));
                shell.AddButton(yes, V.Primary, () => Answer(q, true));
                shell.AddButton(no, V.Secondary, () => Answer(q, false));
                break;
            case ChoicePrompt c:
                shell.Set(OptionalChoice.Eyebrow(null, resolving), c.Text, ResolvingLine ?? "");
                shell.AddButton(yes, V.Primary, () => Submit(Intents.ChooseYesNo(c, true)));
                shell.AddButton(no, V.Secondary, () => Submit(Intents.ChooseYesNo(c, false)));
                break;
        }
    }

    private Control AlwaysBox()
    {
        var box = new CheckBox
        {
            Text = "Always choose this  (A)",
            ButtonPressed = _always,
            FocusMode = Control.FocusModeEnum.All,
            Shortcut = new Shortcut { Events = [new InputEventKey { Keycode = Key.A }] },
            ShortcutInTooltip = false,
            TooltipText = "The button you press is the answer each later time this ability asks, for the rest of the game.",
        };
        box.Toggled += on => _always = on;
        // Space is not a ui_accept key here (it is the big button): on the focused box it ticks
        // the box, and must not answer the question.
        box.GuiInput += e =>
        {
            if (e is not InputEventKey { Keycode: Key.Space, Pressed: true } key) return;
            if (!key.Echo) box.ButtonPressed = !box.ButtonPressed;
            box.AcceptEvent();
        };
        return Tagged(box, AlwaysTag);
    }

    public const string AlwaysTag = "always-choose";

    private static Control Centred(Control c)
    {
        var cc = new CenterContainer();
        cc.AddChild(c);
        return cc;
    }
}

/// <summary>A prompt the client cannot answer: show what the engine asked, write it to the log
/// folder as a defect report, and offer Concede. Never a dead end.</summary>
public sealed class UnknownController(MatchScreen screen, PromptModel prompt) : ModalController(screen, prompt)
{
    private string? _savedTo;

    public override void Enter()
    {
        _savedTo = DefectLog.Write(Prompt, Vm.View);
        base.Enter();
        Cluster.Set("The client cannot answer this", "See the window above.");
    }

    protected override void Build(ModalShell shell)
    {
        shell.PanelWidth = 680;
        var reason = Prompt is UnknownPrompt u ? u.Reason : "The engine asked for a choice but offered nothing to choose from.";
        shell.Set("Something went wrong", "The engine asked something this client cannot answer",
            "This is a defect, not your mistake. You can concede this game and start another.");
        var details = $"[b]Asked:[/b] {Escape(Prompt.Raw.Label ?? Prompt.Text)}\n[b]Expected answer:[/b] {Escape(string.Join(", ", Prompt.Raw.ExpectedKinds))}\n[b]Why:[/b] {Escape(reason)}"
            + (_savedTo != null ? $"\n[b]Saved for a bug report:[/b] {Escape(_savedTo)}" : "");
        var text = new RichTextLabel { BbcodeEnabled = true, FitContent = true, SelectionEnabled = true, CustomMinimumSize = new Vector2(620, 0) };
        text.Text = details;
        shell.Body.AddChild(Panel(V.Info, text));
        shell.AddButton("Concede this game", V.Primary, () => _ = Vm.Concede());
    }

    private static string Escape(string s) => s.Replace("[", "[lb]");
}

/// <summary>Writes an unanswerable prompt to <c>user://logs</c> for a bug report.</summary>
public static class DefectLog
{
    public static string? Write(PromptModel prompt, MatchView view)
    {
        try
        {
            var dir = ProjectSettings.GlobalizePath("user://logs");
            System.IO.Directory.CreateDirectory(dir);
            var path = System.IO.Path.Combine(dir, $"prompt-defect-{Autoload.SessionHost.Now:yyyyMMdd-HHmmss}.json");
            var json = System.Text.Json.JsonSerializer.Serialize(new
            {
                kind = prompt.GetType().Name,
                reason = (prompt as UnknownPrompt)?.Reason,
                turn = view.TurnNumber,
                phase = view.Phase,
                prompt = prompt.Raw,
            }, new System.Text.Json.JsonSerializerOptions { WriteIndented = true });
            System.IO.File.WriteAllText(path, json);
            GD.PushWarning($"[match] unanswerable prompt written to {path}");
            return "user://logs/" + System.IO.Path.GetFileName(path);
        }
        catch (Exception e)
        {
            GD.PushWarning($"[match] could not write the prompt defect log: {e.Message}");
            return null;
        }
    }
}

/// <summary>Library search on the zone fan (#166, CR 701.19): the screen's <see cref="FanView"/>
/// shows the whole library in order; "Take X" (Space), or "Find nothing" where the engine allows it.
/// Esc does nothing.</summary>
public sealed class FanController(MatchScreen screen, LibraryPickPrompt prompt) : PromptController(screen)
{
    public override bool? Picked(Guid permanentId) => null;

    private FanView? _fan;
    private Button? _take;

    public override bool OwnsFan => true;

    public override void Enter()
    {
        Cluster.Set("Answer the question", "");
        Cluster.SetPrimary("Answer above", null);
        Cluster.SetSecondary();
        _fan = Screen.OpenFan(prompt);
        _fan.Picked += OnPicked;
        Show();
        _fan.FocusFan();
    }

    private void OnPicked(Guid id) => Buttons();

    public override void Refresh() => Show();

    public override void Exit()
    {
        if (_fan == null || !GodotObject.IsInstanceValid(_fan)) return;
        _fan.Picked -= OnPicked;
        _fan.Hold();
        _fan = null;
    }

    private IReadOnlyList<CardSnapshotDto> Cards => prompt.Library.Count > 0 ? prompt.Library : prompt.Candidates;

    private void Show()
    {
        if (_fan == null) return;
        var eligible = prompt.Candidates.Select(c => c.InstanceId).ToHashSet();
        // Next to the buttons it would be missed under the arc: a refusal goes with the heading, else
        // the line saying a spell or ability is resolving (#115).
        var rejection = Screen.Rejection;
        var resolving = prompt.CanCancelCast ? null : OptionalChoice.Resolving(Vm.Resolving, View);
        _fan.Show(prompt, new FanData(prompt.IsSearch ? FanCopy.LibraryEyebrow : FanCopy.LookEyebrow(Cards.Count), prompt.Text,
            prompt.IsSearch ? FanCopy.LibrarySub(eligible.Count, Cards.Count) : FanCopy.ZoneSub(eligible.Count, Cards.Count),
            rejection ?? resolving, rejection != null,
            Cards.Select(c => new FanCard(c.InstanceId, CardFace.FromName(c.Name, Vm.Cards, c.Power, c.Toughness))).ToList(), eligible) { Deck = prompt.IsSearch });
        Buttons();
    }

    private void Buttons()
    {
        if (_fan == null) return;
        var chosen = _fan.Selected;
        _take = Button(chosen is Guid g ? FanCopy.Take(Cards.First(c => c.InstanceId == g).Name) : FanCopy.ChooseACard, V.Primary,
            () => Submit(Intents.LibraryPick(_fan?.Selected)));
        _take.Disabled = chosen == null;
        if (chosen != null) _take.AddChild(new Keycap { Key = "Space" });
        var buttons = new List<Button> { _take };
        if (prompt.CanDecline) buttons.Add(Button(OptionalChoice.Decline(prompt)!, V.Secondary, () => Submit(Intents.LibraryPick(null))));
        if (OptionalChoice.CancelLabel(prompt) is { } cancel)
            buttons.Add(ModalController.Tagged(Button(cancel, V.Secondary, () => Submit(Intents.CancelCast())), "cancel-cast"));
        _fan.SetButtons(buttons.ToArray());
    }

    public override void Primary()
    {
        if (_take is { Disabled: false } take && GodotObject.IsInstanceValid(take)) take.EmitSignal(BaseButton.SignalName.Pressed);
    }

    /// <summary>Esc never declines a search; it takes the cast back when the engine offers it (CR 601.2).</summary>
    public override void Cancel()
    {
        if (prompt.CanCancelCast) Submit(Intents.CancelCast());
    }

    public override void DebugStage()
    {
        if (_fan != null && prompt.Candidates.Count > 0) _fan.DebugSelect(prompt.Candidates[0].InstanceId);
    }
}
