using Godot;
using Majik.Client.Game.Scenes;
using Majik.Client.Game.Table;
using Majik.Client.Game.Theme;
using Majik.Client.Ui.Board;
using Majik.Client.Ui.Decks;
using static Majik.Client.Game.Theme.UiKit;
using V = Majik.Client.Game.Theme.NightglassTheme.V;

namespace Majik.Client.Game.Ui.Builder;

/// <summary>
/// The card the player rests on, large, and under it what the engine says of the deck. The card is
/// the only thing on the screen that may have a picture.
/// </summary>
public partial class CardSide : VBoxContainer
{
    private readonly BuilderCardPreview _preview = new();
    private readonly CurveStrip _curve = new(panel: true, Majik.Client.Session.Decks.CardFilter.ManaValueBuckets);
    private readonly Label _kinds = Label("", V.Small, wrap: true);
    private readonly HBoxContainer _colours = new();
    private readonly Label _headline = Label("", V.Heading, wrap: true);
    private readonly VBoxContainer _reasons = new();
    private readonly ScrollContainer _scroll;

    public Button Done { get; }

    /// <summary>The list of reasons; a focus stop when there is more of it than fits.</summary>
    public Control Reasons => _scroll;

    /// <summary>The large card (the preview sweep).</summary>
    public CardNode Card => _preview.Card;

    public CardSide(Action done)
    {
        AddThemeConstantOverride("separation", 12);
        Resized += () => _preview.PreviewHeight =
            Mathf.Clamp(Size.Y - Tokens.BuilderVerdictHeight, Tokens.BuilderCardHeight, Tokens.BuilderCardHeightMax);
        AddChild(_preview);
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
        _colours.AddThemeConstantOverride("separation", 4);
        _curve.TooltipText = BuilderCopy.Curve;
        _curve.MouseFilter = MouseFilterEnum.Pass;
        _curve.SizeFlagsHorizontal = SizeFlags.ShrinkCenter;
        AddChild(VBox(4, _curve, _kinds, _colours));
        var verdict = VBox(8, _headline, _scroll).Expand(true, true);
        AddChild(Panel(V.Log, Margin(verdict, 4, 2, 0, 2)).Expand(true, true));
        Done = Button(BuilderCopy.Done, V.Primary, done, Tokens.PrimaryHeight);
        AddChild(Done);
    }

    public void ShowCard(string? name) => _preview.ShowNamed(name);

    public void ShowFace(CardFace face) => _preview.ShowFace(face);

    /// <summary>The deck's curve, its kinds, and how many cards of each colour.</summary>
    public void ShowStats(DeckStats stats)
    {
        _curve.Set(stats.Curve);
        _kinds.Text = BuilderCopy.Kinds(stats.Lands, stats.Creatures, stats.Others);
        foreach (var old in _colours.GetChildren())
        {
            _colours.RemoveChild(old);
            old.QueueFree();
        }
        foreach (var (colour, cards) in stats.Colours)
        {
            var pip = new ManaPips { PipSize = Tokens.BuilderPip, SizeFlagsVertical = SizeFlags.ShrinkCenter };
            pip.SetCost($"{{{colour}}}");
            _colours.AddChild(pip);
            _colours.AddChild(Label(cards.ToString(System.Globalization.CultureInfo.InvariantCulture), V.Small));
        }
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
