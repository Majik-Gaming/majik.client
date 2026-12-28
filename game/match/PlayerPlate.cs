using Godot;
using Majik.Client.Game.Theme;
using Majik.Client.Presentation.Cards;
using Majik.Client.Presentation.Match;
using Majik.Client.Ui.Board;
using Majik.Client.Ui.Paint;
using Majik.Client.Ui.Interaction;
using static Majik.Client.Game.Theme.UiKit;
using V = Majik.Client.Game.Theme.NightglassTheme.V;

namespace Majik.Client.Game.Table;

/// <summary>The player plate (left side): life ring, name, a status line (hand size or mana
/// pool), the library's count and the graveyard and exile piles (<see cref="ZonePile"/>, #153). The
/// life ring is a real button: it is how a player is chosen as a target.</summary>
public partial class PlayerPlate : VBoxContainer
{
    private readonly bool _isYou;
    private readonly Button _life;
    private readonly Label _name;
    private readonly Label _status;
    private readonly HBoxContainer _pips;
    private readonly PanelContainer _library;
    private readonly Label _libraryCount;
    private readonly ZonePile _grave;
    private readonly ZonePile _exile;
    private PlayerView? _player;
    private readonly Label _priority;
    private readonly Button _show;
    private readonly Button _phased, _phasedTag;
    private int _phasedCount;
    private readonly Label _turn;
    private bool _hasTurn;
    private readonly Control _zones;
    private string _ringState = "";
    private readonly CommandSlot _command;
    private readonly Label _libraryLine;
    private readonly Label _commanderDamage;

    private const int LifeRingSize = 64, InfoGap = 12, PlateGap = 10, DamageEntries = 2, TurnDrop = 6;
    private const int InfoRowGap = 4, PhasedTagFont = 11;

    public PlayerPlate(bool isYou)
    {
        _isYou = isYou;
        AddThemeConstantOverride("separation", PlateGap);
        _life = new Button { CustomMinimumSize = new Vector2(LifeRingSize, LifeRingSize), FocusMode = FocusModeEnum.All, ThemeTypeVariation = V.LifeRing };
        _life.Pressed += () => { if (_player != null) LifeClicked?.Invoke(_player.Id); };
        _name = Label("", V.Eyebrow);
        _name.AddThemeColorOverride("font_color", Tokens.Text);
        _name.AddThemeFontSizeOverride("font_size", 15);
        _status = Label("", V.Muted, wrap: true);
        // A wrapped label's minimum height is its line count at the width it has now. A plate
        // made for a seat that joins a laid-out column (#190) would start at width 0, one word a
        // line, and the column sorted with that height keeps it. Start at the width the plate
        // gives it (the left column less the life ring and the gap).
        _status.Size = new Vector2(Tokens.LeftColumn - LifeRingSize - InfoGap, 0);
        _pips = HBox(3);
        _priority = Label("Has priority", V.Small);
        _priority.AddThemeColorOverride("font_color", Tokens.Brass);
        _priority.TooltipText = "This player is deciding what to do (CR 117)";
        _priority.MouseFilter = MouseFilterEnum.Pass;
        _priority.Visible = false;
        // Only on a short plate (another player whose side of the table is not the one drawn).
        _show = Button("Show board", V.ChipSmall, () => { if (_player != null) ShowClicked?.Invoke(_player.Id); });
        _show.SizeFlagsHorizontal = SizeFlags.ShrinkBegin;
        _show.Visible = false;
        void OpenPhased() { if (_player != null) ZoneClicked?.Invoke(_player, ZoneFan.PhasedOutZone); }
        _phased = Button("", V.ChipSmall, OpenPhased);
        _phased.SizeFlagsHorizontal = SizeFlags.ShrinkBegin;
        _phased.Visible = false;
        _phasedTag = Button("", null, OpenPhased);
        _phasedTag.Visible = false;
        var tagBox = NightglassTheme.Box(Tokens.PhasingCaption, Tokens.FrameHairline, 1, 8);
        tagBox.ContentMarginLeft = tagBox.ContentMarginRight = 6;
        foreach (var state in new[] { "normal", "hover", "pressed", "hover_pressed" })
            _phasedTag.AddThemeStyleboxOverride(state, tagBox);
        _phasedTag.AddThemeStyleboxOverride("focus", NightglassTheme.FocusRing(8, 2));
        _phasedTag.AddThemeFontSizeOverride("font_size", PhasedTagFont);
        // A Commander game (#187): the command zone takes the library's place among the piles, so
        // the count is a line of its own; a short plate puts the tax beside the hand count; and the
        // commander damage taken is under the zones (CR 903.10a).
        _libraryLine = Label("", V.Muted);
        _libraryLine.Visible = false;
        var info = VBox(InfoRowGap, _name, _priority, _status, _libraryLine, _pips, _show, _phased);
        info.SizeFlagsVertical = SizeFlags.ShrinkCenter;
        info.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        info.CustomMinimumSize = new Vector2(110, 0);
        AddChild(HBox(InfoGap, _life, info));

        // "TURN" sits on the foot of the life sphere, so whose turn it is costs no height.
        _turn = Label("TURN", V.Tag, HorizontalAlignment.Center);
        _turn.AddThemeStyleboxOverride("normal", NightglassTheme.Box(Tokens.Brass, Tokens.Brass, 0, 8));
        _turn.AddThemeColorOverride("font_color", Tokens.TurnText);
        _turn.MouseFilter = MouseFilterEnum.Ignore;
        _turn.Visible = false;
        _life.AddChild(_turn);
        _turn.SetAnchorsAndOffsetsPreset(LayoutPreset.CenterBottom);
        _turn.GrowHorizontal = GrowDirection.Both;
        _turn.GrowVertical = GrowDirection.Begin;
        // Hung a little below the sphere, clear of the life total.
        _turn.OffsetTop += TurnDrop;
        _turn.OffsetBottom += TurnDrop;

        // Where the column has no room for another row, the phased-out count hangs on the sphere's head.
        _life.AddChild(_phasedTag);
        _phasedTag.SetAnchorsAndOffsetsPreset(LayoutPreset.CenterTop);
        _phasedTag.GrowHorizontal = GrowDirection.Both;
        _phasedTag.OffsetTop -= TurnDrop;
        _phasedTag.OffsetBottom -= TurnDrop;

        _libraryCount = Label("0", V.Badge, HorizontalAlignment.Center);
        _library = Panel(V.Info, VBox(0, Label("Library", V.Muted, HorizontalAlignment.Center), _libraryCount));
        _library.TooltipText = "Cards left in the library";
        _library.MouseFilter = MouseFilterEnum.Pass;
        _library.CustomMinimumSize = new Vector2(0, Tokens.PileHeight);
        _grave = new ZonePile("Grave");
        _grave.Pressed += () => ZoneClicked?.Invoke(_player!, "Graveyard");
        _exile = new ZonePile("Exile");
        _exile.Pressed += () => ZoneClicked?.Invoke(_player!, "Exile");
        _command = new CommandSlot { Visible = false };
        // A little wider than a pile: its caption is the longest word of the row.
        _command.SizeFlagsStretchRatio = Tokens.CommandStretch;
        _zones = HBox(6, _library.Expand(), _command.Expand(), _grave.Expand(), _exile.Expand());
        AddChild(_zones);
        _commanderDamage = Label("", V.Muted, wrap: true);
        _commanderDamage.Size = new Vector2(Tokens.LeftColumn, 0);
        _commanderDamage.Visible = false;
        AddChild(_commanderDamage);
        SetRing("");
    }

    public event Action<Guid>? LifeClicked;
    public event Action<PlayerView, string>? ZoneClicked;

    /// <summary>"Show board" on a short plate: draw this player's side of the table.</summary>
    public event Action<Guid>? ShowClicked;

    /// <summary>Mark the plate of the player whose turn it is: a tag on the life sphere and a brass
    /// bar down the left edge.</summary>
    public void ShowTurn(bool theirs)
    {
        _turn.Visible = theirs;
        if (_hasTurn == theirs) return;
        _hasTurn = theirs;
        QueueRedraw();
    }

    public override void _Draw()
    {
        if (_hasTurn) DrawRect(new Rect2(-9, 0, 4, Size.Y), Tokens.Brass);
    }

    /// <summary>The short plate's "Show board" (the via-UI driver presses it).</summary>
    public Button ShowBoardButton => _show;
    public Button PhasedOutButton => PhasedOutTagged ? _phasedTag : _phased;

    /// <summary>The count is the tag on the life sphere, not a row of the plate.</summary>
    public bool PhasedOutTagged => _phasedTag.Visible;

    /// <summary>The height the chip's row adds to a plate.</summary>
    public float PhasedRowHeight => _phased.GetCombinedMinimumSize().Y + InfoRowGap;

    public void RenderPhasedOut(MatchView view, PlayerView player)
    {
        var tagged = PhasedOutTagged;
        _phasedCount = player.PhasedOut.Count;
        ShowPhasedOut(tagged);
        if (_phasedCount == 0) return;
        _phased.Text = $"{_phasedCount} phased out";
        _phasedTag.Text = $"{_phasedCount} out";
        _phased.TooltipText = _phasedTag.TooltipText = ZoneFan.PhasingTooltip(view, player);
    }

    public void ShowPhasedOut(bool tagged)
    {
        _phased.Visible = _phasedCount > 0 && !tagged;
        _phasedTag.Visible = _phasedCount > 0 && tagged;
    }

    /// <summary>A short plate (#190): another player whose battlefield is not the one drawn. The
    /// life ring, name and status stay (the player can still be picked as a target); the library
    /// and the piles show only while a pile is lit, and "Show board" brings their side up.</summary>
    public bool Compact { get; set; }

    /// <summary>Where the library is on this plate: its tile, or its line in a Commander game.</summary>
    public Control LibraryButton => _library.Visible ? _library : _libraryLine;

    /// <summary>The edge of the library readout, or the seat caption on a compact plate.</summary>
    public Control ShuffleAnchor => _libraryCount.IsVisibleInTree() ? _libraryCount
        : _libraryLine.IsVisibleInTree() ? _libraryLine : _name;

    /// <summary>The room the commander card is drawn in, or null while the plate shows no command zone.</summary>
    public Control? CommandArea => _command.IsVisibleInTree() ? _command.CardArea : null;

    /// <summary>The command zone's card room, shown or not (to follow its moves).</summary>
    public Control CommandRoom => _command.CardArea;

    /// <summary>Printed card data, for the faces on the piles.</summary>
    public ICardInfoService? Cards { get; set; }

    /// <summary>The current prompt lets this player be picked (audit).</summary>
    public bool IsSelectable { get; private set; }
    public ZonePile GraveButton => _grave;
    public ZonePile ExileButton => _exile;
    public Button LifeRing => _life;

    /// <summary>What says it is your turn: the status line, else the life sphere.</summary>
    public Control TurnAnchor => _status.IsVisibleInTree() ? _status : _life;

    /// <summary>The graveyard / exile piles that hold cards you can cast or choose now (in the Tab ring).</summary>
    public IEnumerable<Control> LitZones => new[] { _grave, _exile }.Where(p => p.IsLit);

    /// <summary>Show <paramref name="player"/>; <paramref name="selectable"/> lights the life ring
    /// cyan (a legal target / choice), <paramref name="chosen"/> brighter. A pile with cards the
    /// prompt lets you act on shows their count: gold to cast or use, cyan (<paramref name="choose"/>)
    /// to pick for a target or choice (#92).</summary>
    public void Render(PlayerView player, bool selectable, bool chosen, string? statusOverride = null, bool hasPriority = false,
        int castableFromGrave = 0, int castableFromExile = 0, bool choose = false, string? commandCost = null, int? lethalDamage = null)
    {
        _player = player;
        IsSelectable = selectable;
        _life.Text = player.Life.ToString();
        _life.TooltipText = $"{player.Name}: {player.Life} life";
        // "Bot · Burn", as the mockup writes it.
        _name.Text = _isYou ? "You" : player.Name.Replace(" — ", " · ");
        _libraryCount.Text = player.LibraryCount.ToString();
        _grave.Render(player.Graveyard, Cards, castableFromGrave, choose);
        _exile.Render(player.Exile, Cards, castableFromExile, choose);
        _status.Text = statusOverride ?? (_isYou ? "" : Compact && CommanderReadout.Applies(player) ? CommanderReadout.ShortStatus(player)
            : $"{player.HandCount} card{(player.HandCount == 1 ? "" : "s")} in hand");
        _status.ThemeTypeVariation = statusOverride != null ? V.Warning : V.Muted;
        // A selectable player's caption ("Legal target") is cyan, the colour of what can be picked.
        if (statusOverride != null && selectable) _status.AddThemeColorOverride("font_color", Tokens.TargetCaption);
        else _status.RemoveThemeColorOverride("font_color");
        _status.Visible = _status.Text.Length > 0;
        RenderPips(player.Mana);
        _life.Disabled = false;
        _priority.Visible = hasPriority;
        _show.Visible = Compact;
        _show.TooltipText = $"Show {player.ShortName}'s side of the table";
        _zones.Visible = !Compact || _grave.IsLit || _exile.IsLit;
        RenderCommander(player, commandCost, lethalDamage);
        SetRing(chosen ? "chosen" : selectable ? "target" : player.IsActive ? "active" : "");
    }

    private void RenderCommander(PlayerView player, string? commandCost, int? lethalDamage)
    {
        var commander = CommanderReadout.Applies(player);
        _library.Visible = !commander;
        _command.Visible = commander;
        if (commander) _command.Render(player, commandCost);
        _libraryLine.Text = $"{player.LibraryCount} in library";
        _libraryLine.Visible = commander && !Compact;
        // The blocks sit closer and the life ring stays round: the column has less to spare.
        AddThemeConstantOverride("separation", commander ? Tokens.CommandPlateGap : PlateGap);
        _life.SizeFlagsVertical = commander ? SizeFlags.ShrinkCenter : SizeFlags.Fill;
        _status.TooltipText = commander && Compact ? CommanderReadout.Names(player) : "";
        _status.MouseFilter = commander && Compact ? MouseFilterEnum.Pass : MouseFilterEnum.Ignore;
        _commanderDamage.Text = (Compact ? CommanderReadout.MostDamage(player, lethalDamage)
            : CommanderReadout.Damage(player, lethalDamage, DamageEntries)) ?? "";
        _commanderDamage.TooltipText = CommanderReadout.Damage(player, lethalDamage) ?? "";
        _commanderDamage.MouseFilter = MouseFilterEnum.Pass;
        _commanderDamage.Visible = _commanderDamage.Text.Length > 0;
        _commanderDamage.ThemeTypeVariation = CommanderReadout.IsLethal(player, lethalDamage) ? V.Warning : V.Muted;
    }

    private void RenderPips(Majik.Core.Api.Dtos.ManaPoolDto mana)
    {
        foreach (var c in _pips.GetChildren()) c.QueueFree();
        void Add(char colour, int n)
        {
            for (var i = 0; i < Math.Min(n, 8); i++)
            {
                var pip = new Label { Text = colour == 'C' ? "◇" : colour.ToString(), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
                pip.CustomMinimumSize = new Vector2(20, 20);
                pip.ThemeTypeVariation = V.Tag;
                pip.AddThemeStyleboxOverride("normal", NightglassTheme.Box(Tokens.Pip(colour), Tokens.Pip(colour), 0, 10));
                pip.AddThemeFontSizeOverride("font_size", Tokens.FontBodyMin);
                pip.TooltipText = $"{colour} mana in your pool";
                pip.MouseFilter = MouseFilterEnum.Pass;
                _pips.AddChild(pip);
            }
        }
        Add('W', mana.White);
        Add('U', mana.Blue);
        Add('B', mana.Black);
        Add('R', mana.Red);
        Add('G', mana.Green);
        Add('C', mana.Colorless + mana.Generic);
        _pips.Visible = _pips.GetChildCount() > 0;
    }

    private void SetRing(string state)
    {
        if (state == _ringState && _life.HasThemeStyleboxOverride("normal")) return;
        _ringState = state;
        // A lit sphere (radial highlight) in a brass ring with a soft outer ring (mockup);
        // a prompt's colour replaces the ring and adds its glow.
        var (ring, glow, width) = state switch
        {
            "chosen" => (Tokens.CyanBright, (Color?)(Tokens.CyanGlow with { A = 0.85f }), 4),
            "target" => (Tokens.Cyan, Tokens.CyanGlow, 3),
            "active" => (Tokens.Gold, Tokens.GoldGlow with { A = 0.5f }, 2),
            _ => (Tokens.Rgb(0xb8894a), (Color?)null, 2),
        };
        // The button component (#28): the ring inside the sphere's edge, the glow round it.
        var look = Tokens.Buttons.Life(_isYou, ring, width, glow);
        var name = $"life:{_isYou}:{state}";
        foreach (var (s, b) in new[] { ("normal", ButtonState.Rest), ("hover", ButtonState.Hover), ("pressed", ButtonState.On), ("hover_pressed", ButtonState.On), ("disabled", ButtonState.Rest) })
            _life.AddThemeStyleboxOverride(s, new ButtonBox(look, b, name));
        _life.AddThemeStyleboxOverride("focus", new ButtonBox(look, ButtonState.Rest, name, focus: true));
        _life.MouseDefaultCursorShape = state is "target" or "chosen" ? CursorShape.PointingHand : CursorShape.Arrow;
    }
}
