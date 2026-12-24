using Godot;
using Majik.Client.Game.Table;
using Majik.Client.Game.Theme;
using Majik.Client.Presentation.Cards;
using Majik.Client.Ui.Board;
using Majik.Client.Ui.Decks;
using Majik.Client.Ui.Layout;
using static Majik.Client.Game.Theme.UiKit;
using V = Majik.Client.Game.Theme.NightglassTheme.V;

namespace Majik.Client.Game.Ui.Builder;

/// <summary>
/// The card the player rests on, large, and under it what the engine says of the deck. The card is
/// the only thing on the screen that may have a picture.
/// </summary>
public partial class CardSide : VBoxContainer
{
    private readonly Control _slot = new() { MouseFilter = MouseFilterEnum.Ignore };
    private readonly CardNode _card = new() { MouseFilter = MouseFilterEnum.Ignore, Preview = true, Visible = false, KeyboardFocusable = false, PreviewArtMin = Tokens.FanPreviewArtMin,
        PreviewHeightStep = Tokens.BuilderPreviewStep };
    private readonly Label _hint = Label(BuilderCopy.PreviewHint, V.Muted, HorizontalAlignment.Center, wrap: true);
    private readonly Label _headline = Label("", V.Heading, wrap: true);
    private readonly VBoxContainer _reasons = new();
    private readonly ScrollContainer _scroll;
    private string? _shown;

    public Button Done { get; }

    /// <summary>The list of reasons; a focus stop when there is more of it than fits.</summary>
    public Control Reasons => _scroll;

    public CardSide(Action done)
    {
        AddThemeConstantOverride("separation", 12);
        _slot.CustomMinimumSize = new Vector2(Tokens.BuilderSideWidth, Tokens.BuilderCardHeight);
        _hint.SetAnchorsAndOffsetsPreset(LayoutPreset.HcenterWide);
        _slot.AddChild(_hint);
        _slot.AddChild(_card);
        _card.FrameHeightChanged += () => Callable.From(Place).CallDeferred();
        _slot.Resized += Place;
        // A tall window gives the card more room; the verdict keeps what it needs.
        Resized += () => _slot.CustomMinimumSize = new Vector2(Tokens.BuilderSideWidth,
            Mathf.Clamp(Size.Y - Tokens.BuilderVerdictHeight, Tokens.BuilderCardHeight, Tokens.BuilderCardHeightMax));
        AddChild(_slot);
        _reasons.AddThemeConstantOverride("separation", 6);
        _reasons.Expand();
        _scroll = new ScrollContainer { HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled }.Expand(true, true);
        _scroll.AddChild(Margin(_reasons, 0, 0, 10, 0).Expand());
        _scroll.GuiInput += e =>
        {
            if (e is not InputEventKey { Pressed: true } key || key.Keycode is not (Key.Up or Key.Down)) return;
            _scroll.ScrollVertical += key.Keycode == Key.Up ? -32 : 32;
            _scroll.AcceptEvent();
        };
        var verdict = VBox(8, _headline, _scroll).Expand(true, true);
        AddChild(Panel(V.Log, Margin(verdict, 4, 2, 0, 2)).Expand(true, true));
        Done = Button(BuilderCopy.Done, V.Primary, done, Tokens.PrimaryHeight);
        AddChild(Done);
    }

    public void ShowCard(string? name)
    {
        if (name == _shown) return;
        _shown = name;
        _card.Visible = name != null;
        _hint.Visible = name == null;
        if (name == null) return;
        // A long rules text grows the painted frame; it is then scaled to fit (as in the zone fan),
        // so it never runs over the verdict.
        _card.PreviewMaxHeight = _slot.CustomMinimumSize.Y * CardNode.Canonical.X / (Tokens.BuilderSideWidth * 0.7f);
        _card.SetFace(CardFace.FromName(name, CardInfoService.Shared));
        _card.SetLook(CardGlow.None, false);
        Place();
    }

    private void Place()
    {
        if (!_card.Visible || _slot.Size.X <= 0) return;
        var width = Mathf.Min(_slot.Size.X, _slot.Size.Y * CardNode.Canonical.X / _card.FrameHeight);
        _card.MoveTo(new Placement(new Box((_slot.Size.X - width) / 2, 0, width, width * CardNode.Canonical.Y / CardNode.Canonical.X), 0, 0), false);
    }

    public void ShowVerdict(BuilderVerdict verdict)
    {
        _headline.Text = verdict.Headline;
        _headline.ThemeTypeVariation = verdict.State is VerdictState.NotReady or VerdictState.Failed ? V.Warning : V.Heading;
        foreach (var old in _reasons.GetChildren())
        {
            _reasons.RemoveChild(old);
            old.QueueFree();
        }
        foreach (var reason in verdict.Reasons) _reasons.AddChild(Label(reason, V.Sub, wrap: true));
        _scroll.FocusMode = verdict.Reasons.Count > 0 ? FocusModeEnum.All : FocusModeEnum.None;
    }
}
