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

/// <summary>The large card preview shared by the deck builder and the card-name prompt.</summary>
public partial class BuilderCardPreview : Control
{
    private readonly CardNode _card = new() { MouseFilter = MouseFilterEnum.Ignore, Preview = true, Visible = false, KeyboardFocusable = false, PreviewArtMin = Tokens.FanPreviewArtMin,
        PreviewHeightStep = Tokens.BuilderPreviewStep };
    private readonly Label _hint = Label(BuilderCopy.PreviewHint, V.Muted, HorizontalAlignment.Center, wrap: true);
    private string? _shown;
    public CardNode Card => _card;
    public string Hint { set => _hint.Text = value; }

    public BuilderCardPreview()
    {
        MouseFilter = MouseFilterEnum.Ignore;
        PreviewHeight = Tokens.BuilderCardHeight;
        _hint.SetAnchorsAndOffsetsPreset(LayoutPreset.HcenterWide);
        AddChild(_hint);
        AddChild(_card);
        _card.FrameHeightChanged += () => Callable.From(Place).CallDeferred();
        Resized += Place;
    }

    public float PreviewHeight
    {
        set => CustomMinimumSize = new Vector2(Tokens.BuilderSideWidth, value);
    }

    public void ShowNamed(string? name)
    {
        if (name == _shown) return;
        _shown = name;
        ShowFace(name == null ? null : CardFace.FromName(name, CardInfoService.Shared));
    }

    public void ShowFace(CardFace? face)
    {
        _card.Visible = face != null;
        _hint.Visible = face == null;
        if (face == null) return;
        _card.PreviewMaxHeight = CustomMinimumSize.Y * CardNode.Canonical.X / (Tokens.BuilderSideWidth * 0.7f);
        _card.SetFace(face);
        _card.SetLook(CardGlow.None, false);
        Place();
    }

    private void Place()
    {
        if (!_card.Visible || Size.X <= 0) return;
        var width = Mathf.Min(Size.X, Size.Y * CardNode.Canonical.X / _card.FrameHeight);
        _card.MoveTo(new Placement(new Box((Size.X - width) / 2, 0, width, width * CardNode.Canonical.Y / CardNode.Canonical.X), 0, 0), false);
    }
}
