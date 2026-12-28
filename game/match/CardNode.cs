using Godot;
using Majik.Client.Game.Autoload;
using Majik.Client.Game.Theme;
using Majik.Client.Presentation.Match;
using Majik.Client.Ui.Board;
using Majik.Client.Ui.Layout;
using static Majik.Client.Game.Theme.UiKit;
using V = Majik.Client.Game.Theme.NightglassTheme.V;

namespace Majik.Client.Game.Table;

/// <summary>
/// The card scene. Shows the real card image when it is cached; until then a text-only frame
/// (name, cost, type line, rules text, P/T). The client draws nothing on the card face; it adds
/// only what sits around it: glow, dimming, tapped rotation, a current P/T badge, counters, a
/// tag ("Attacking") and a pile count. Built at one canonical size and scaled to its slot, so
/// the absolute layout inside it is the only absolute layout in the client.
/// </summary>
public partial class CardNode : Control
{
    /// <summary>The size every face is built at (today's hand card); slots scale it (#39: the hand
    /// card itself is a sizing-rule output, <see cref="Tokens.CardHand"/>).</summary>
    public static readonly Vector2 Canonical = new(156, 218);

    private static readonly Shader FaceShader = new()
    {
        Code = """
            shader_type canvas_item;
            uniform float radius = 0.0475;
            uniform float aspect = 1.393;
            uniform float brightness = 1.0;
            uniform float saturation = 1.0;
            void fragment() {
                // COLOR arrives as texture x modulate (measured: sampling TEXTURE again and
                // multiplying squared the image, about 100 -> 55 on a mid-dark art).
                vec4 c = COLOR;
                vec2 size = vec2(1.0, aspect);
                vec2 p = UV * size;
                vec2 q = abs(p - size * 0.5) - (size * 0.5 - vec2(radius));
                float d = length(max(q, 0.0)) + min(max(q.x, q.y), 0.0) - radius;
                // Edge feather in screen pixels (fwidth), so a card drawn small or turned
                // keeps a smooth silhouette; a fixed UV width was under half a pixel on lands.
                float w = max(fwidth(d), 1e-5) * 0.75;
                float a = 1.0 - smoothstep(-w, w, d);
                float g = dot(c.rgb, vec3(0.299, 0.587, 0.114));
                c.rgb = mix(vec3(g), c.rgb, saturation) * brightness;
                COLOR = vec4(c.rgb, c.a * a);
            }
            """,
    };

    // The quad that shows the baked face (see "Baked face" below): brightness and saturation for
    // the dim, premultiplied alpha because a transparent viewport renders premultiplied colour.
    private static readonly Shader QuadShader = new()
    {
        Code = """
            shader_type canvas_item;
            render_mode blend_premul_alpha;
            uniform float brightness = 1.0;
            uniform float saturation = 1.0;
            void fragment() {
                // COLOR is texture x modulate; the texture is premultiplied, so the modulate's
                // alpha (COLOR.a / texture alpha) must scale the colour too.
                vec4 t = texture(TEXTURE, UV);
                vec4 c = COLOR;
                float ma = t.a > 0.0001 ? c.a / t.a : 1.0;
                float g = dot(c.rgb, vec3(0.299, 0.587, 0.114));
                c.rgb = mix(vec3(g), c.rgb, saturation) * brightness;
                COLOR = vec4(c.rgb * ma, c.a);
            }
            """,
    };

    private readonly Panel _glow = new() { MouseFilter = MouseFilterEnum.Ignore };
    private readonly TextureRect _art = new()
    {
        MouseFilter = MouseFilterEnum.Ignore,
        ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
        StretchMode = TextureRect.StretchModeEnum.Scale,
    };
    private readonly ShaderMaterial _material = new() { Shader = FaceShader };
    // The painted frame of a card without an image (Nightglass board E): body, name bar, art
    // window, type bar, text box. A hidden card draws its back (_compact) instead.
    private readonly Control _frame;
    private readonly TextureRect _body = new() { MouseFilter = MouseFilterEnum.Ignore, ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize, StretchMode = TextureRect.StretchModeEnum.Scale };
    private readonly TextureRect _artWin = new() { MouseFilter = MouseFilterEnum.Ignore, ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize, StretchMode = TextureRect.StretchModeEnum.Scale };
    private readonly PanelContainer _nameBar, _typeBar, _textBox;
    private readonly Panel _shadow = new() { MouseFilter = MouseFilterEnum.Ignore };
    private readonly Panel _artRing = new() { MouseFilter = MouseFilterEnum.Ignore, Visible = false };
    private readonly VBoxContainer _full;
    private readonly CenterContainer _compact;
    private readonly Label _name, _cost, _type, _typePt, _text, _bigName;
    private readonly PanelContainer _ptBadge, _loyaltyBadge, _counterBadge, _levelsBadge, _tagPill, _countPill;
    private readonly Label _pt, _loyalty, _counters, _levels, _tag, _count;
    private readonly TapMark _tapMark;
    private readonly RefusedMark _refusedMark;
    private readonly PanelContainer _tokenBadge;
    private readonly CommanderMark _commanderMark;
    private readonly AddedMark _addedMark;

    /// <summary>Audit (#38): the badges drawn on this card now (plaque, counters, tag, pile count, tap mark).</summary>
    public IEnumerable<Control> ShownBadges =>
        new Control[] { _ptBadge, _loyaltyBadge, _counterBadge, _levelsBadge, _tagPill, _countPill, _tapMark, _refusedMark, _commanderMark, _addedMark }.Where(b => b.Visible && b.IsVisibleInTree());

    /// <summary>Audit (#38): the name bar's box in the card's own (canonical) coordinates (the top
    /// of the frame, through the bar), or null when the face is not drawn.</summary>
    public Rect2? NameBarBox => Baked && !HasBakedFace ? null
        : new Rect2(0, 0, Body.X, Tokens.FramePad + _nameBar.Size.Y);

    /// <summary>The tap mark when it is shown (a tapped compact tile; audit).</summary>
    public Control? TapMarkBadge => _tapMark.Visible ? _tapMark : null;
    private Tween? _move;
    private Tween? _pulse;
    private Tween? _castPulse;
    private bool _casting;
    private readonly PanelContainer _stripTab;
    private readonly Label _stripText;
    private readonly ManaPips _stripPips = new();
    private readonly ManaPips _costPips = new();
    private CardGlow _glowKind = (CardGlow)(-1);
    private float _scale = 1;
    private bool _dim;
    private Placement? _target;
    private string? _imageName;

    internal static int Created { get; private set; }

    public CardNode()
    {
        Created++;
        Size = Canonical;
        TextureFilter = TextureFilterEnum.LinearWithMipmaps; // scaled text and paint stay crisp
        CustomMinimumSize = Canonical;
        PivotOffset = Canonical / 2;
        MouseFilter = MouseFilterEnum.Stop;
        MouseDefaultCursorShape = CursorShape.PointingHand;

        // Every card sits on a deep soft shadow (mockup: 0 12px 26px, 55-60% black).
        _shadow.Size = Canonical;
        AddChild(_shadow);
        AddChild(_glow);
        _glow.Size = Canonical;
        _quad.Material = _quadMaterial;
        AddChild(_quad);
        AddChild(_face);

        _art.Size = Canonical;
        _art.Material = _material;
        _art.Visible = false;
        _face.AddChild(_art);
        // A brass inner hairline over the image.
        var hairline = NightglassTheme.Box(new Color(0, 0, 0, 0), Tokens.FrameHairline, 1, Mathf.RoundToInt(Canonical.X * Tokens.CardCornerFraction));
        hairline.DrawCenter = false;
        _artRing.AddThemeStyleboxOverride("panel", hairline);
        _artRing.Size = Canonical;

        // Name bar: the name in Marcellus (up to two lines, cut between words) and the cost pips.
        _name = Label("", V.CardName, wrap: true);
        _name.AutowrapMode = TextServer.AutowrapMode.Word;
        _name.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        _name.MaxLinesVisible = 2;
        // Fit again when the bar's real width changes (its cost pips or a neighbour's layout).
        _name.Resized += () =>
        {
            if (Mathf.Abs(_name.Size.X - _fittedNameWidth) > 0.5f) CallDeferred(MethodName.FitName);
        };
        _name.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
        _name.SetMeta("audit_area", "name-bar");
        _cost = Label("", V.CardCost);
        _cost.Visible = false; // keeps the text for the font-scale pass; the pips show it
        _costPips.PipSize = 15;
        _costPips.SizeFlagsVertical = SizeFlags.ShrinkBegin;
        _nameBar = Panel(V.FrameBar, HBox(4, _name, _cost, _costPips));
        _nameBar.MouseFilter = MouseFilterEnum.Ignore;
        // Type bar: the type line, and on a hand card its P/T (the plaque is below the window edge).
        _type = Label("", V.CardType);
        _type.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        _type.ClipText = true;
        _type.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
        _typePt = Label("", V.CardType, HorizontalAlignment.Right);
        _typePt.AddThemeColorOverride("font_color", Tokens.FrameInk);
        _typeBar = Panel(V.FrameBar, HBox(4, _type, _typePt));
        _typeBar.MouseFilter = MouseFilterEnum.Ignore;
        // Text box: rules text, cut at the last whole line (the preview shows all of it).
        _text = Label("", V.CardText, wrap: true);
        _text.AutowrapMode = TextServer.AutowrapMode.Word;
        _text.SizeFlagsVertical = SizeFlags.ExpandFill;
        _text.ClipText = true;
        _text.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
        _text.Resized += FitRulesText;
        _textBox = Panel(V.FrameText, _text);
        _textBox.MouseFilter = MouseFilterEnum.Ignore;
        _artWin.SizeFlagsVertical = SizeFlags.ExpandFill;
        _artWin.Resized += UpdateArtWindow;
        _full = VBox(5, _nameBar, _artWin, _typeBar, _textBox);
        _full.MouseFilter = MouseFilterEnum.Ignore;
        _full.Position = new Vector2(Tokens.FramePad, Tokens.FramePad);
        _full.Size = Canonical - new Vector2(Tokens.FramePad * 2, Tokens.FramePad * 2);
        _bigName = Label("", V.CardBig, HorizontalAlignment.Center, wrap: true);
        _bigName.CustomMinimumSize = new Vector2(Canonical.X - 20, 0);
        _bigName.AutowrapMode = TextServer.AutowrapMode.Word;
        _compact = new CenterContainer { MouseFilter = MouseFilterEnum.Ignore };
        _compact.AddChild(_bigName);
        _frame = new Control { MouseFilter = MouseFilterEnum.Ignore, Size = Canonical };
        _body.Size = Canonical;
        _frame.AddChild(_body);
        _frame.AddChild(_full);
        _frame.AddChild(_compact.Full());
        _face.AddChild(_frame);
        _face.AddChild(_artRing);

        _focusRing.Size = Canonical;
        AddChild(_focusRing);
        _sourceRing.Size = Canonical;
        AddChild(_sourceRing);
        FocusEntered += () =>
        {
            ShowRing();
            Hovered?.Invoke(this, true);
        };
        FocusExited += () =>
        {
            ShowRing();
            Hovered?.Invoke(this, false);
        };
        FocusMode = FocusModeEnum.None;

        // Strip tab: on a covered hand card, a cost chip, and the name when the printed one is cut.
        _stripText = Label("", V.Small);
        _stripText.ClipText = true;
        _stripText.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
        _stripPips.PipSize = 14;
        _stripPips.SizeFlagsVertical = SizeFlags.ShrinkCenter;
        _stripTab = Panel(V.BadgePanel, HBox(4, _stripPips, _stripText));
        _stripTab.MouseFilter = MouseFilterEnum.Ignore;
        _stripTab.ClipContents = true;
        _stripTab.Visible = false;
        _face.AddChild(_stripTab);

        // A tapped text frame: the frame turns, the name stays upright (centred, up to two lines).
        _uprightName = Label("", V.CardName, HorizontalAlignment.Center, wrap: true);
        _uprightName.AutowrapMode = TextServer.AutowrapMode.Word;
        _uprightName.VerticalAlignment = VerticalAlignment.Center;
        _uprightName.MaxLinesVisible = 2;
        _uprightName.ClipText = true;
        _uprightName.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
        _uprightName.SetMeta("audit_area", "name-bar");
        _uprightName.MouseFilter = MouseFilterEnum.Ignore;
        _uprightName.AddThemeStyleboxOverride("normal", NightglassTheme.Box(Tokens.FrameBar with { A = 0.78f }, Tokens.FrameHairline, 1, 7));
        _uprightName.Visible = false;
        AddChild(_uprightName);

        // An ability on the stack over its source card: a scrim dims the card, a panel names the ability.
        var scrim = new StyleBoxFlat { BgColor = new Color(Tokens.TableEdge, 0.55f) };
        scrim.SetCornerRadiusAll(Mathf.RoundToInt(Canonical.X * Tokens.CardCornerFraction));
        _abilityScrim = new Panel { MouseFilter = MouseFilterEnum.Ignore, Visible = false, Size = Canonical };
        _abilityScrim.AddThemeStyleboxOverride("panel", scrim);
        _face.AddChild(_abilityScrim);
        _abilityTitle = Label("", V.CardName, HorizontalAlignment.Center, wrap: true);
        _abilityTitle.AutowrapMode = TextServer.AutowrapMode.Word;
        _abilityTitle.MaxLinesVisible = 3;
        _abilityTitle.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
        _abilityKind = Label("", V.Small, HorizontalAlignment.Center);
        // The ability's own text (StackObjectDto.RulesText), cut with an ellipsis on the board;
        // the enlarged preview shows it whole.
        _abilityText = Label("", V.CardText, HorizontalAlignment.Left, wrap: true);
        _abilityText.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        _abilityText.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
        _abilityPanel = Panel(V.BadgePanel, VBox(2, _abilityTitle, _abilityKind, _abilityText));
        _abilityPanel.MouseFilter = MouseFilterEnum.Ignore;
        _abilityPanel.Visible = false;
        _face.AddChild(_abilityPanel);

        (_ptBadge, _pt) = Badge(V.BadgePanel, V.Badge);
        (_loyaltyBadge, _loyalty) = Badge(V.LoyaltyPanel, V.Badge);
        (_counterBadge, _counters) = Badge(V.BadgePanel, V.Small);
        (_levelsBadge, _levels) = Badge(V.BadgePanel, V.Small);
        (_tagPill, _tag) = Badge(V.Pill, V.Tag);
        (_countPill, _count) = Badge(V.Pill, V.Tag);
        (_tokenBadge, var tokenText) = Badge(V.BadgePanel, V.Small);
        tokenText.Text = "Token";
        _tokenBadge.Hide();
        _tapMark = new TapMark { Visible = false };
        AddChild(_tapMark);
        _refusedMark = new RefusedMark { Visible = false };
        AddChild(_refusedMark);
        _commanderMark = new CommanderMark { Visible = false };
        AddChild(_commanderMark);
        _addedMark = new AddedMark { Visible = false };
        AddChild(_addedMark);
        foreach (var b in new Control[] { _ptBadge, _loyaltyBadge, _counterBadge, _levelsBadge, _tagPill, _countPill }) b.Visible = false;
        AddToGroup(FacesGroup);
        _body.Texture = Paints.CardBack(Canonical, Tokens.FrameRadius / Canonical.X);
        _full.Hide();
        _bigName.Text = "Majik";
        _nameBar.Resized += () =>
        {
            if (CompactTile && Face.IsToken) UpdateBadges();
        };
        VisibilityChanged += QueueCapture;
    }

    /// <summary>Instance id (or stack object id) this node shows.</summary>
    public Guid Key { get; set; }

    /// <summary>The card as of the last render (null for stack abilities and previews).</summary>
    public CardView? Card { get; set; }

    public BoardZone Zone
    {
        get => _zone;
        set
        {
            if (_zone == value) return;
            _zone = value;
            UpdateFocusable();
            UpdateFrameParts();
            MarkFaceDirty();
        }
    }

    private BoardZone _zone;

    /// <summary>The enlarged preview: the whole rules text, shrunk to fit.</summary>
    public bool Preview
    {
        get => _preview;
        set
        {
            _preview = value;
            // The preview is upright and large: it draws its face live (a growing frame, no bake).
            if (value) LeaveBaked();
            else if (IsInsideTree()) EnterBaked();
            // #77: drawn large and live, its text in MSDF fonts (sharp at any scale); board cards
            // keep the root theme's mipmapped fonts.
            Theme = value ? NightglassTheme.PreviewTheme : null;
            _costPips.PipFont = value ? NightglassTheme.PreviewPipFont : null;
            UpdateFrameParts();
        }
    }

    private bool _preview;

    /// <summary>A compact tile (#34): the half row of noncreature, nonland permanents. The frame is
    /// only its name bar and art window, <see cref="Tokens.CompactFrameHeight"/> tall; an image shows
    /// its top part (<see cref="Tokens.CompactImageCrop"/>: name and art of the standard layout).
    /// Badges, rings and the hit area follow the tile's shape.</summary>
    public bool CompactTile
    {
        get => _compactTile;
        set
        {
            if (value == _compactTile) return;
            _compactTile = value;
            var body = Body;
            Size = CustomMinimumSize = body;
            PivotOffset = body / 2;
            _focusRing.Size = _sourceRing.Size = _artRing.Size = _art.Size = body;
            if (_artSource != null) _art.Texture = ArtTexture(_artSource);
            UpdateFrameParts();
            UpdateBadges();
            MarkFaceDirty();
        }
    }

    private bool _compactTile;
    private Texture2D? _artSource;

    /// <summary>The card's own shape in canonical pixels: a card, or a compact tile.</summary>
    private Vector2 Body => _compactTile ? new Vector2(Canonical.X, Tokens.CompactFrameHeight) : Canonical;

    // A compact tile shows the top of the image (name and art), cropped to the tile's shape.
    private Texture2D ArtTexture(Texture2D source)
    {
        if (!_compactTile) return source;
        var size = source.GetSize();
        var crop = Tokens.CompactImageCrop;
        return new AtlasTexture { Atlas = source, Region = new Rect2(size.X * crop.Position.X, size.Y * crop.Position.Y, size.X * crop.Size.X, size.Y * crop.Size.Y) };
    }

    /// <summary>The painted frame's height (canonical pixels): taller than a card only in the
    /// preview, which grows downward to show the whole rules text before its type shrinks.</summary>
    public float FrameHeight { get; private set; } = Canonical.Y;

    /// <summary>The frame grew or shrank (the preview re-lays itself out; an image arriving resets it).</summary>
    public event Action? FrameHeightChanged;

    /// <summary>Preview: the tallest frame its panel has room for (canonical pixels).</summary>
    public float PreviewMaxHeight { get; set; } = Canonical.Y;

    /// <summary>The least height of a painted preview's art window. Where the room is short (the zone
    /// fan) a smaller one keeps long rules text from shrinking the whole card.</summary>
    public float PreviewArtMin { get; set; } = Tokens.PreviewArtMin;

    /// <summary>Preview: the frame grows in steps of this many canonical pixels, and its art window is
    /// painted in as coarse ones; 0 fits it to the text. A frame is painted once for each colour and
    /// height, some 50 ms and most of a megabyte: where a player looks through hundreds of cards,
    /// few heights keep that rare.</summary>
    public int PreviewHeightStep { get; set; }

    private void SetFrameHeight(float height)
    {
        height = Mathf.Round(height);
        if (Mathf.IsEqualApprox(height, FrameHeight)) return;
        FrameHeight = height;
        FrameHeightChanged?.Invoke();
        var size = new Vector2(Canonical.X, height);
        _frame.Size = _body.Size = _shadow.Size = _glow.Size = size;
        _full.Size = size - new Vector2(Tokens.FramePad * 2, Tokens.FramePad * 2);
        if (!Face.IsHidden) _body.Texture = Paints.FrameBody((Face.Source ?? Face).Tint, size);
    }

    /// <summary>Whether Tab / arrow keys may land here; null = automatic (a card in hand, or
    /// any card glowing as actionable). Modal tiles set it from whether they can be clicked.</summary>
    public bool? KeyboardFocusable
    {
        get => _keyboardFocusable;
        set { _keyboardFocusable = value; UpdateFocusable(); }
    }

    private bool? _keyboardFocusable;
    private readonly Panel _focusRing = new() { MouseFilter = MouseFilterEnum.Ignore, Visible = false };
    private readonly Panel _sourceRing = new() { MouseFilter = MouseFilterEnum.Ignore, Visible = false };

    private bool _hovered;

    /// <summary>Ring this hand card as the one under the pointer: the same ring keyboard focus draws.
    /// The card itself stays where it is (<c>HandFanLayout</c>).</summary>
    public void SetHovered(bool on)
    {
        if (_hovered == on) return;
        _hovered = on;
        ShowRing();
    }

    /// <summary>Whether the pointer / focus ring is drawn.</summary>
    public bool Ringed => _focusRing.Visible;

    private void ShowRing()
    {
        var on = _hovered || HasFocus();
        if (on)
        {
            var width = Mathf.Clamp(Mathf.RoundToInt(2 / _scale), 2, 5);
            _focusRing.AddThemeStyleboxOverride("panel", NightglassTheme.FocusRing(Mathf.RoundToInt(Canonical.X * Tokens.CardCornerFraction) + 4, width));
        }
        _focusRing.Visible = on;
    }

    /// <summary>Ring this permanent as the source of the hovered stack object (ember: the stack).</summary>
    public void SetSourceMark(bool on)
    {
        if (on)
        {
            var width = Mathf.Clamp(Mathf.RoundToInt(3 / _scale), 3, 6);
            _sourceRing.AddThemeStyleboxOverride("panel", NightglassTheme.FocusRing(Mathf.RoundToInt(Canonical.X * Tokens.CardCornerFraction) + 4, width, Tokens.Ember));
        }
        _sourceRing.Visible = on;
    }

    private void UpdateFocusable()
    {
        var can = !Leaving && (_keyboardFocusable ?? (_zone is BoardZone.Hand or BoardZone.ShownHand or BoardZone.Command || (_glowKind > CardGlow.None && !_dim)));
        FocusMode = can ? FocusModeEnum.All : FocusModeEnum.None;
        if (!can && HasFocus()) ReleaseFocus();
    }

    public CardFace Face { get; private set; } = CardFace.Hidden;

    /// <summary>Leaving the board: no longer clickable or re-targeted.</summary>
    public bool Leaving
    {
        get => _leaving;
        set { _leaving = value; UpdateFocusable(); }
    }

    private bool _leaving;

    public event Action<CardNode, MouseButton>? Clicked;
    public event Action<CardNode, bool>? Hovered;

    private static bool ReduceMotion => SessionHost.Instance?.Settings.ReduceMotion ?? false;

    /// <summary>Debug (<c>--freeze-cues</c>): every event cue stops at its peak and stays there, so
    /// the gallery can capture the countered flash, the trigger pulse and the casting glow.</summary>
    public static bool FreezeCues { get; set; }

    private static void Freeze(Tween t, double peak)
    {
        if (!FreezeCues) return;
        t.CustomStep(peak);
        t.Pause();
    }

    private (PanelContainer, Label) Badge(string panel, string label)
    {
        var l = Label("", label, HorizontalAlignment.Center);
        var p = Panel(panel, l);
        p.MouseFilter = MouseFilterEnum.Ignore;
        AddChild(p);
        return (p, l);
    }

    // The compact frame wraps between words only; a word too long for the card shrinks the
    // font instead of being split ("Bloodstained" never becomes "Bloodstain / ed").
    private void FitBigName()
    {
        _bigName.RemoveThemeFontSizeOverride("font_size");
        var font = _bigName.GetThemeFont("font");
        var size = _bigName.GetThemeFontSize("font_size");
        var words = _bigName.Text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        float Widest(int s) => words.Length == 0 ? 0 : words.Max(w => font.GetStringSize(w, HorizontalAlignment.Left, -1, s).X);
        var fit = size;
        while (fit > 12 && Widest(fit) > Canonical.X - 20) fit--;
        if (fit != size) _bigName.AddThemeFontSizeOverride("font_size", fit);
    }

    /// <summary>A covered hand card (only <paramref name="visibleWidth"/> canonical pixels of its
    /// left edge in view; null = the whole card): a cost chip at the strip's top left, plus the
    /// name when the printed name is cut (<see cref="HandTab"/>). The name shrinks to a floor
    /// size before it is cut at a word boundary.</summary>
    private bool _handCostCovered = true;
    private (float? Width, bool CostCovered, string Name, string Cost, bool HasArt, bool Hidden, float? NameEnd)? _handTab;
    private (string Text, float Scale)? _bottomTab;

    public void SetStrip(float? visibleWidth, bool costCovered = true)
    {
        _handStrip = visibleWidth;
        _handCostCovered = costCovered;
        if (visibleWidth == null && !_stripTab.Visible) return;
        float? nameEnd = visibleWidth.HasValue && !_art.Visible ? PaintedNameEnd() : null;
        var key = (visibleWidth, costCovered, Face.Name, Face.ManaCost, _art.Visible, Face.IsHidden, nameEnd);
        if (_handTab == key) return;
        _handTab = key;
        _bottomTab = null;
        _bottomStrip = false;
        MarkFaceDirty();
        var tab = HandTab.For(visibleWidth, Canonical.X, Face.Name, Face.ManaCost, _art.Visible, Face.IsHidden,
            nameEnd, costCovered);
        _stripTab.Visible = tab.Any;
        if (!tab.Any) return;
        _stripPips.SetCost(tab.Cost ? Face.ManaCost : null);
        _stripPips.Visible = tab.Cost;
        var width = Mathf.Max(24f, visibleWidth!.Value - 8);
        var name = "";
        var room = width - 12 - (tab.Cost ? _stripPips.CustomMinimumSize.X + 4 : 0);
        if (tab.Name)
        {
            var font = _stripText.GetThemeFont("font");
            var (text, size) = TextFit.Fit(Face.Name, room, Tokens.FontSmall, StripFontFloor,
                (t, sz) => font.GetStringSize(t, HorizontalAlignment.Left, -1, sz).X);
            // Never a cut name ("Monast…"): the whole name fits, or the tab shows only the cost.
            name = text == Face.Name ? text : "";
            _stripText.AddThemeFontSizeOverride("font_size", size);
        }
        _stripText.Text = name;
        _stripText.SetMeta("audit_area", "hand-tab");
        _stripText.Visible = name.Length > 0;
        if (!_stripPips.Visible && !_stripText.Visible)
        {
            _stripTab.Visible = false;
            return;
        }
        // A cost-only chip is just wide enough for its pips.
        PlaceStrip(Vector2.Zero, _stripText.Visible ? width : Mathf.Min(width, _stripPips.CustomMinimumSize.X + 12), 1f,
            _stripText.Visible ? room : 0);
        // It hangs over the card's top edge, so the printed name under it stays readable.
        _stripTab.Position = new Vector2(3, -_stripTab.Size.Y + 6);
    }

    // Where the painted frame's name ends (canonical pixels): its first line, as drawn.
    private float PaintedNameEnd()
    {
        var font = _name.GetThemeFont("font");
        var size = _name.GetThemeFontSize("font_size");
        var width = font.GetStringSize(Face.Name, HorizontalAlignment.Left, -1, size).X;
        var room = Mathf.Max(1, _name.Size.X);
        return Tokens.FramePad + _nameBar.Position.X + _name.Position.X + 8 + Mathf.Min(width, room) + 4;
    }

    /// <summary>Smallest size a strip name shrinks to before it is cut.</summary>
    private const int StripFontFloor = 12; // above the legibility floor (11.2 px), which the audit checks on tabs

    // The last hand strip width, so the tab is redone when the image arrives (the printed name
    // then shows and the name tab may go).
    private float? _handStrip;

    /// <summary>A stack object covered by the one above it shows only its bottom edge: label it
    /// there with <paramref name="text"/> (null hides the tab).</summary>
    public void SetBottomStrip(string? text)
    {
        _handStrip = null;
        if (text == null && !_stripTab.Visible) return;
        if (text != null && _bottomTab == (text, _scale)) return;
        _bottomTab = text == null ? null : (text, _scale);
        _handTab = null;
        _stripTab.Visible = text != null;
        _bottomStrip = text != null;
        UpdateAbilityPanel(Mathf.Clamp(1f / _scale, 1f, 1.6f));
        MarkFaceDirty();
        if (text == null) return;
        _stripPips.Visible = false;
        _stripText.Visible = true;
        _stripText.RemoveThemeFontSizeOverride("font_size");
        _stripText.Text = text;
        var k = Mathf.Clamp(1f / _scale, 1f, 1.4f);
        var width = (Canonical.X - 10) / k;
        PlaceStrip(new Vector2(5, 0), width, k, width - 12);
        _stripTab.Position = new Vector2(5, Body.Y - _stripTab.Size.Y * k - 5);
    }

    private void PlaceStrip(Vector2 at, float width, float scale, float textWidth)
    {
        _stripTab.Scale = new Vector2(scale, scale);
        _stripTab.Position = at;
        _stripTab.Size = new Vector2(width, 0);
        _stripText.CustomMinimumSize = new Vector2(Mathf.Max(0, textWidth), 0);
        _stripTab.Size = new Vector2(width, _stripTab.GetCombinedMinimumSize().Y);
    }

    /// <summary>A spell still being cast (CR 601.2): its glow breathes and the face is held back
    /// a little, so it never reads as a resolved-ready stack object.</summary>
    public void SetCasting(bool casting)
    {
        if (casting == _casting) return;
        _casting = casting;
        _castPulse?.Kill();
        _castPulse = null;
        ApplyCasting();
        if (casting && !ReduceMotion)
        {
            _castPulse = CreateTween().SetLoops();
            _castPulse.TweenProperty(_glow, "modulate:a", 0.35f, 0.45).SetTrans(Tween.TransitionType.Sine);
            _castPulse.TweenProperty(_glow, "modulate:a", 1f, 0.45).SetTrans(Tween.TransitionType.Sine);
            Freeze(_castPulse, 0.3); // part-way down the breath, so the frame shows it held back
        }
        else _glow.Modulate = Colors.White;
    }

    /// <summary>One short pulse (a triggered ability's source). Never queues: a pulse already
    /// running is simply restarted. Skipped under reduce motion.</summary>
    public void PulseOnce()
    {
        if (ReduceMotion || Leaving || !IsInsideTree()) return;
        _flash?.Kill();
        _flash = CreateTween();
        _flash.TweenProperty(this, "modulate", new Color(1.35f, 1.25f, 1.1f), 0.09);
        _flash.TweenProperty(this, "modulate", Colors.White, 0.13);
        Freeze(_flash, 0.09);
    }

    private Tween? _flash;

    /// <summary>Set before it leaves: a countered spell flashes and fades instead of travelling.</summary>
    public bool Countered { get; set; }

    /// <summary>Centre of where the card is going (its last placement), not where a running
    /// tween has it now; null before it was ever placed.</summary>
    // ── Read-only state for the layout audit (debug/LayoutAudit) ──
    public CardGlow GlowKind => _glowKind < CardGlow.None ? CardGlow.None : _glowKind;
    public bool IsDim => _dim;

    /// <summary>The token the glow ring is drawn in ("gold", "cyan", "ember", "green"; "" without a glow).</summary>
    public string GlowColourName => !_glow.Visible ? "" : _glowRing == Tokens.Gold ? "gold"
        : _glowRing == Tokens.Cyan || _glowRing == Tokens.CyanBright ? "cyan"
        : _glowRing == Tokens.Ember ? "ember" : _glowRing == Tokens.Green ? "green" : "other";

    private Color _glowRing;

    public bool IsMoving => _move != null && _move.IsValid() && _move.IsRunning();

    /// <summary>Where the layout put this card is not where it is (after any move finished).</summary>
    public bool OffTarget
    {
        get
        {
            if (_target is not { } p) return false;
            var s = p.Rect.Width / Canonical.X;
            var want = new Vector2(p.Rect.X, p.Rect.Y) - PivotOffset * (1 - s);
            return Position.DistanceTo(want) > 1 || Mathf.Abs(Scale.X - s) > 0.01f;
        }
    }

    /// <summary>A land pile this card belongs to (cards of one pile overlap by design).</summary>
    public string? Pile { get; set; }

    /// <summary>Where the card is headed (or rests).</summary>
    public Placement? Target => _target;

    public Vector2? RestCentre => _target is { } t ? new Vector2(t.Rect.CentreX, t.Rect.CentreY) : null;

    /// <summary>Last shown as a spell being cast (a cancelled cast may return it to the hand).</summary>
    public bool WasBeingCast { get; set; }

    /// <summary>A stack node: the card it comes from (<c>StackItemView.SourceCardId</c>).</summary>
    public Guid? SourceCardId { get; set; }

    // Keep text legible on scaled-down cards: a card shown smaller than its canonical size
    // drops the rules text (the hover preview shows it) and grows the remaining labels so they
    // stay near their canonical on-screen size.
    private void ApplyTextScale()
    {
        // A preview's fonts never follow the scale it is drawn at: they set its frame's height, and its
        // owner picks the scale from that height (FanView, PreviewPanel, the deck builder). Following
        // it, two sizes can each ask for the other, without end.
        var scale = _preview ? 1f : _scale;
        var k = Mathf.Clamp(1f / scale, 1f, 1.45f);
        // The name keeps a readable size even on a land (mockup: 12.5 px on a 72 px card).
        var kName = Mathf.Clamp(1f / scale, 1f, 1.9f);
        _costPips.PipSize = Mathf.Round(15 * k);
        foreach (var (label, size) in new[] { (_name, 13), (_cost, 12), (_type, 12), (_typePt, 12) })
        {
            var want = Mathf.RoundToInt(size * (label == _name ? kName : k));
            if (want == size) label.RemoveThemeFontSizeOverride("font_size");
            else label.AddThemeFontSizeOverride("font_size", want);
            if (label == _name) _nameSize = want;
            if (label == _type) _typeSize = want;
        }
        UpdateFrameParts();
        FitName();
        FitType();
    }

    private int _typeSize = 12;

    // The type line fits its bar by shrinking (down to Tokens.TypeShrinkFloor), never by an ellipsis.
    private void FitType()
    {
        if (_type.Text.Length == 0) return;
        var font = _type.GetThemeFont("font");
        var room = Canonical.X - Tokens.FramePad * 2 - 16;
        // A painted preview or modal tile ends its type line with the P/T (#26): the line fits beside it.
        if (_typePt.Visible && _typePt.Text.Length > 0)
            room -= _typePt.GetThemeFont("font").GetStringSize(_typePt.Text, HorizontalAlignment.Left, -1, _typePt.GetThemeFontSize("font_size")).X + 4;
        var floor = Mathf.RoundToInt(_typeSize * Tokens.TypeShrinkFloor);
        var (_, size) = TextFit.Fit(_type.Text, room, _typeSize, floor, (t, sz) => font.GetStringSize(t, HorizontalAlignment.Left, -1, sz).X);
        if (_type.GetThemeFontSize("font_size") == size) return;
        _type.AddThemeFontSizeOverride("font_size", size);
        MarkFaceDirty();
    }

    /// <summary>Whether the name, or the rules text, is not all drawn (the preview sweep).</summary>
    public (bool Name, bool Rules) CutText()
    {
        static bool Cut(Label l) => l.IsVisibleInTree() && l.Text.Length > 0 && (l.GetVisibleLineCount() == 0 || l.GetVisibleLineCount() < l.GetLineCount());
        return (Cut(_name), _textBox.Visible && Cut(_text));
    }

    /// <summary>The size the name was fitted to, in canonical pixels (the preview sweep).</summary>
    public int NameFontSize => _name.GetThemeFontSize("font_size");

    private int _nameSize = 13;
    public string Probe() => $"lines={_name.GetLineCount()} visible={_name.GetVisibleLineCount()} size={_name.Size} bar={_nameBar.Size.Y} font={_name.GetThemeFontSize("font_size")} frame={FrameHeight} text={_text.GetLineCount()}/{_text.GetVisibleLineCount()}";
    private float _fittedNameWidth = -1;

    // The name fits its bar: one line, shrinking a little; else two lines (the bar grows to hold
    // them), shrinking until they hold it. Never cut: a name bar never shows "…".
    private void FitName()
    {
        if (_name.Text.Length == 0) return;
        var font = _name.GetThemeFont("font");
        var pips = _costPips.Visible && _costPips.CustomMinimumSize.X > 0 ? _costPips.CustomMinimumSize.X + 4 : 0;
        var room = Canonical.X - Tokens.FramePad * 2 - 16 - pips;
        // The label's real width when laid out (it can be narrower than the estimate).
        if (_name.Size.X > 1) room = Mathf.Min(room, _name.Size.X);
        if (_fittedNameWidth != _name.Size.X) MarkFaceDirty();
        _fittedNameWidth = _name.Size.X;
        var floor = Mathf.RoundToInt(_nameSize * Tokens.NameShrinkFloor);
        var (_, size) = TextFit.Fit(_name.Text, room, _nameSize, floor, (t, sz) => font.GetStringSize(t, HorizontalAlignment.Left, -1, sz).X);
        var lines = 1;
        if (font.GetStringSize(_name.Text, HorizontalAlignment.Left, -1, size).X > room)
            // A little slack: the label's own wrap can break slightly earlier than the measure.
            (lines, size) = TextFit.FitLines(_name.Text, room - Tokens.NameWrapSlack, _nameSize, 2,
                (t, sz) => font.GetStringSize(t, HorizontalAlignment.Left, -1, sz).X);
        var oldSize = _name.GetThemeFontSize("font_size");
        if (oldSize != size) _name.AddThemeFontSizeOverride("font_size", size);
        // The label's own wrap is the judge: its shaping can break a line earlier than the measure
        // (seen at 1920x1080, "Dragon's / Rage / Channeler"); shrink until it holds the lines.
        while (_name.Size.X > 1 && _name.GetLineCount() > lines && size > 8)
            _name.AddThemeFontSizeOverride("font_size", --size);
        // The preview's label is clipped (SetFace), so its height is this one alone: it needs the line
        // spacing too, or the label draws only the first of two lines.
        var spacing = _preview ? (lines - 1) * _name.GetThemeConstant("line_spacing") : 0;
        var minimum = new Vector2(0, Mathf.Ceil(lines * font.GetHeight(size) + spacing));
        var changed = oldSize != size || _name.CustomMinimumSize != minimum;
        if (changed) MarkFaceDirty();
        _name.CustomMinimumSize = minimum;
        // A second line, or a smaller name, changes what the preview's frame has to hold.
        if (changed && _preview && !_art.Visible) FitPreviewText();
    }

    // Which parts of the painted frame show: the name bar and art always; the type bar on a modal
    // tile and the preview; the text box there and on the stack. A hand or battlefield card is
    // name and art, as in the mockup (its P/T is the plaque; the preview has the rest).
    private void UpdateFrameParts()
    {
        if (_typeBar == null) return;
        var printed = Face.Source ?? Face;
        var roomy = _zone is BoardZone.Modal || _preview;
        _typeBar.Visible = roomy && printed.TypeLine.Length > 0;
        // A painted modal tile or preview has its P/T at the end of the type line, as a printed
        // card does, not a plaque over the rules text or the next tile (#26).
        _typePt.Text = PlaqueInTypeBar ? Plaque ?? "" : "";
        _typePt.Visible = _typePt.Text.Length > 0;
        _textBox.Visible = (roomy || _zone == BoardZone.Stack) && printed.RulesText.Length > 0;
        // Art and text share the space; in the hand the type bar stays above the window edge.
        _artWin.SizeFlagsStretchRatio = 1f;
        _textBox.SizeFlagsVertical = _preview ? SizeFlags.ShrinkEnd : SizeFlags.ExpandFill;
        _textBox.SizeFlagsStretchRatio = 1.2f;
        _artWin.CustomMinimumSize = new Vector2(0, _preview ? PreviewArtMin : 0);
        _text.ClipText = true;
        if (_preview && !_art.Visible) FitPreviewText();
        else if (_preview) SetFrameHeight(Canonical.Y);
        else
        {
            SetFrameHeight(Body.Y);
            _text.RemoveThemeFontSizeOverride("font_size");
            _text.CustomMinimumSize = Vector2.Zero;
            _text.MaxLinesVisible = -1;
            FitRulesText();
        }
    }

    // The preview shows the whole rules text where the frame can hold it: a tall art window, then the text at a
    // readable size; the frame grows downward (up to the panel's room) before the type shrinks.
    private void FitPreviewText()
    {
        var text = (Face.Source ?? Face).RulesText;
        _text.MaxLinesVisible = -1;
        // Clipping makes the label's minimum height its custom one (the measured text below), not
        // what autowrap reports in a narrow first layout pass; nothing is cut: the height fits.
        _text.ClipText = true;
        _text.TextOverrunBehavior = TextServer.OverrunBehavior.NoTrimming;
        var font = _text.GetThemeFont("font");
        var width = Canonical.X - Tokens.FramePad * 2 - 14;
        var fixedHeight = Tokens.FramePad * 2 + 5 * 3 + PreviewArtMin + 12
            + _nameBar.GetCombinedMinimumSize().Y + (_typeBar.Visible ? _typeBar.GetCombinedMinimumSize().Y : 0);
        var limit = Mathf.Max(Canonical.Y, PreviewMaxHeight);
        var size = Tokens.PreviewTextSize;
        // The measure leaves out the label's line spacing: add it, and half a line of slack.
        float Height(int sz)
        {
            var raw = font.GetMultilineStringSize(text, HorizontalAlignment.Left, width, sz).Y;
            return raw + Mathf.CeilToInt(raw / font.GetHeight(sz)) * _text.GetThemeConstant("line_spacing") + font.GetHeight(sz) * 0.5f;
        }
        var h = Height(size);
        while (fixedHeight + h > limit && size > Tokens.PreviewTextFloor) h = Height(--size);
        if (fixedHeight + h > limit)
        {
            // Too long even so (both faces of a few cards): the lines there is room for, ending in
            // "…", never text drawn below the frame.
            h = limit - fixedHeight;
            var line = font.GetHeight(size) + _text.GetThemeConstant("line_spacing");
            _text.MaxLinesVisible = Math.Max(1, (int)(h / line));
            _text.TextOverrunBehavior = TextServer.OverrunBehavior.TrimWordEllipsis;
        }
        _text.AddThemeFontSizeOverride("font_size", size);
        // An autowrapped label reports no height of its own inside a shrinking box: give it the text's.
        _text.CustomMinimumSize = new Vector2(0, h + 2);
        var over = Mathf.Max(0, fixedHeight + h + 4 - Canonical.Y);
        if (PreviewHeightStep > 0) over = Mathf.Ceil(over / PreviewHeightStep) * PreviewHeightStep;
        SetFrameHeight(Mathf.Min(Canonical.Y + over, limit));
    }

    private void FitRulesText()
    {
        if (_preview) return;
        _text.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
        var line = _text.GetLineHeight() + _text.GetThemeConstant("line_spacing");
        var lines = line <= 0 ? -1 : Math.Max(1, (int)(_text.Size.Y / line));
        if (_text.MaxLinesVisible == lines) return;
        _text.MaxLinesVisible = lines;
        if (_textBox.Visible) MarkFaceDirty();
    }

    // The art window's painted gradient, at its laid-out size (bucketed so few textures exist).
    private void UpdateArtWindow()
    {
        var size = _artWin.Size;
        var tall = Math.Max(4, _preview ? PreviewHeightStep : 0);
        var bucket = new Vector2(Mathf.Ceil(size.X / 4) * 4, Mathf.Ceil(size.Y / tall) * tall);
        var paint = size.X < 4 || size.Y < 4 || Face.IsHidden ? null : Paints.Art((Face.Source ?? Face).Tint, bucket);
        if (paint == _artWin.Texture) return;
        _artWin.Texture = paint;
        if (!_art.Visible) MarkFaceDirty();
    }

    // The drop shadow follows the shape shown (image corners or the painted frame's).
    private void UpdateShadow()
    {
        var radius = _art.Visible ? Mathf.RoundToInt(Canonical.X * Tokens.CardCornerFraction) : Tokens.FrameRadius;
        var box = NightglassTheme.Box(new Color(0, 0, 0, 0), new Color(0, 0, 0, 0), 0, radius, Tokens.CardShadow, Tokens.CardShadowBlur / 2);
        box.ShadowOffset = new Vector2(0, Tokens.CardShadowOffset);
        _shadow.AddThemeStyleboxOverride("panel", box);
    }

    private float _badgeRotation = float.NaN;
    private readonly Label _uprightName;
    private readonly Panel _abilityScrim;
    private readonly PanelContainer _abilityPanel;
    private readonly Label _abilityTitle, _abilityKind, _abilityText;

    /// <summary>Lines of ability text shown on the stack card (more in the preview).</summary>
    public int AbilityTextLines { get; set; } = 4;
    private bool _bottomStrip;

    private void UpdateAbilityPanel(float k)
    {
        var show = Face.Source != null;
        _abilityScrim.Visible = show;
        // A covered stack entry names itself in its bottom strip; the panel would only peek out.
        _abilityPanel.Visible = show && !_bottomStrip;
        if (!show) return;
        _abilityTitle.Text = Face.Name;
        _abilityKind.Text = Face.TypeLine;
        _abilityText.Text = Face.RulesText;
        _abilityText.Visible = Face.RulesText.Length > 0;
        _abilityText.MaxLinesVisible = AbilityTextLines;
        // Readable at any card scale: laid out at on-screen size, across the card's lower half.
        var width = (Canonical.X - 12) / k;
        _abilityPanel.Scale = new Vector2(k, k);
        _abilityPanel.CustomMinimumSize = new Vector2(width, 0);
        _abilityPanel.ResetSize();
        var size = _abilityPanel.GetCombinedMinimumSize();
        _abilityPanel.Size = size;
        // Centred low on the card, kept inside it.
        // (A panel taller than the card starts at its top.)
        var y = Mathf.Min(Canonical.Y * 0.6f - size.Y * k / 2, Canonical.Y - size.Y * k - 6);
        _abilityPanel.Position = new Vector2(6, Mathf.Max(6, y));
    }

    // A turned text frame (tapped, about 90 degrees) shows its name upright instead of sideways.
    private void UpdateUprightName(float k, Vector2 half)
    {
        var turned = Mathf.Abs(Mathf.Sin(Rotation)) > 0.7f;
        var show = turned && _frame.Visible && !Face.IsHidden && Face.Name.Length > 0;
        _uprightName.Visible = show;
        // The turned frame keeps its body and art; its sideways name gives way to an upright one.
        var barColour = show ? Colors.Transparent : Colors.White;
        if (_nameBar.Modulate != barColour)
        {
            _nameBar.Modulate = _typeBar.Modulate = _textBox.Modulate = barColour;
            MarkFaceDirty();
        }
        if (!show) return;
        _uprightName.Text = Face.Name;
        // Lay it out in screen space: the turned card's on-screen width, less a margin.
        var width = (half.X * 2 - 16) / k;
        var nameFont = _uprightName.GetThemeFont("font");
        var (_, fitSize) = TextFit.FitLines(Face.Name, width - 14 - Tokens.NameWrapSlack, Tokens.UprightNameSize, 2,
            (t, sz) => nameFont.GetStringSize(t, HorizontalAlignment.Left, -1, sz).X);
        if (_uprightName.GetThemeFontSize("font_size") != fitSize)
            _uprightName.AddThemeFontSizeOverride("font_size", fitSize);
        _uprightName.Scale = new Vector2(k, k);
        // Size from the fitted text. A wrapped Label caches its minimum height at the
        // previous width until the next layout pass, which can be after a face capture.
        _uprightName.Size = new Vector2(width, _uprightName.Size.Y);
        var lines = Mathf.Clamp(_uprightName.GetLineCount(), 1, 2);
        var height = lines * _uprightName.GetLineHeight()
            + (lines - 1) * _uprightName.GetThemeConstant("line_spacing")
            + _uprightName.GetThemeStylebox("normal").GetMinimumSize().Y;
        var size = new Vector2(width, height);
        _uprightName.Size = size;
        _uprightName.PivotOffset = size / 2;
        _uprightName.Rotation = -Rotation;
        _uprightName.Position = Body / 2 - size / 2;
    }

    public override void _Process(double delta)
    {
        // Badges stay upright while the card face rotates (tapped, CR 701.26a).
        if (!Mathf.IsEqualApprox(Rotation, _badgeRotation)) UpdateBadges();
    }

    public override void _EnterTree()
    {
        // Deferred: a node cannot move its children while it is entering the tree.
        if (!_preview) CallDeferred(MethodName.EnterBaked);
    }

    public override void _Notification(int what)
    {
        if (what == NotificationPredelete) DropBaked();
        if (what == NotificationThemeChanged && Baked && IsInsideTree())
        {
            _face.Theme = GetTree().Root.Theme;
            _handTab = null;
            _bottomTab = null;
            MarkFaceDirty();
        }
    }

    internal static void RefreshMotionIn(SceneTree tree) => tree.CallGroup(FacesGroup, MethodName.RefreshMotion);

    private void RefreshMotion()
    {
        var glow = GlowKind;
        _glowKind = (CardGlow)(-2);
        SetLook(glow, _dim, _slight);
        if (_casting)
        {
            _casting = false;
            SetCasting(true);
        }
        if (ReduceMotion && IsMoving && _target is { } placement) MoveTo(placement, false);
    }

    public override void _ExitTree()
    {
        CancelBake();
        if (_retirement != null)
        {
            Retiring.Remove(_retirement);
            _retirement = null;
        }
        StopFrameWorkIfIdle();
    }

    // ── Baked face ───────────────────────────────────────────────────────
    // Text and 1 px lines drawn by a rotated Control are rasterised at an angle: glyphs snap and
    // wobble along the baseline and hairlines stair-step. So the face (image or painted frame with
    // its text, the hairline, the hand tab, an ability's panel) is rendered upright into a
    // SubViewport at BakeScale x its size with a transparent margin, copied to an ImageTexture with
    // mipmaps, and the card on the board is that one quad: rotating and scaling it never re-draws
    // the text. Paint changes invalidate the quad, and a shared queue limits GPU readbacks per
    // frame. The dim and casting tint go on the quad. Overlays that must stay live
    // (glow, rings, shadow, the badges and the upright name, which counter-rotate to stay upright)
    // are not part of it. The preview draws live (upright, large, a growing frame).
    /// <summary>#39: follows the UI factor (<c>Ui.Layout.UiScale.BakeScale</c>), so faces stay sharp at 4/3 and 2.</summary>
    public static float BakeScale { get; private set; } = 2f;

    /// <summary>Set the bake scale; every face re-bakes when it changes.</summary>
    public static void SetBakeScale(float scale, SceneTree tree)
    {
        if (Mathf.IsEqualApprox(scale, BakeScale)) return;
        BakeScale = scale;
        foreach (var n in tree.GetNodesInGroup(FacesGroup)) if (n is CardNode c) c.RequestRebake();
    }

    private const string FacesGroup = "card-faces";
    public const int BakeMargin = 4;

    private readonly Control _face = new() { MouseFilter = MouseFilterEnum.Ignore, Size = Canonical };
    private readonly TextureRect _quad = new()
    {
        MouseFilter = MouseFilterEnum.Ignore,
        ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
        StretchMode = TextureRect.StretchModeEnum.Scale,
        Visible = false,
    };
    private readonly ShaderMaterial _quadMaterial = new() { Shader = QuadShader };
    // Each capture synchronously reads back an OpenGL render target. Keep the budget shared
    // across every card surface, including pile tops, fans and prompt tiles.
    private const int CapturesPerFrame = 4;
    private const int RetirementsPerFrame = 8;
    private static readonly LinkedList<CardNode> PendingFaces = new();
    private static readonly List<(CardNode Card, int Revision)> Capturing = new(CapturesPerFrame);
    private static readonly LinkedList<CardNode> Retiring = new();
    private static bool _working;
    internal static bool HasFrameWork => _working || PendingFaces.Count != 0 || Capturing.Count != 0 || Retiring.Count != 0;

    private SubViewport? _bakeVp;
    private ImageTexture? _baked;
    private LinkedListNode<CardNode>? _pendingFace, _retirement;
    private int _paintRevision;
    private bool _needsCapture;
    private bool _slight, _refused;
    private Vector2 _bakeOrigin;

    /// <summary>Debug: bakes so far, their total time (capture + mipmaps), and the baked faces alive.</summary>
    public static int Bakes { get; private set; }
    public static double BakeMs { get; private set; }
    public static int BakedAlive { get; private set; }
    public static long BakedBytes { get; private set; }
    public static int PeakAlive { get; private set; }
    public static long PeakBytes { get; private set; }

    private bool Baked => _bakeVp != null;
    internal bool HasBakedFace => _baked != null && _quad.Texture == _baked;

    /// <summary>Reuse the already painted face for a short-lived, input-transparent afterimage.
    /// A card that has not painted yet uses the cue's silhouette alone.</summary>
    public bool PaintAfterimage(TextureRect paint, Vector2 size)
    {
        if (!HasBakedFace || Face.IsHidden || Leaving || !IsVisibleInTree()) return false;
        var ratio = size / Body;
        paint.Texture = _quad.Texture;
        paint.Material = _quad.Material;
        paint.Position = _quad.Position * ratio;
        paint.Size = _quad.Size * ratio;
        paint.Show();
        return true;
    }

    /// <summary>Debug (<c>--no-bake</c>): draw every face live (the before picture for anti-aliasing checks).</summary>
    public static bool BakeOff { get; set; }

    private void EnterBaked()
    {
        if (_preview || BakeOff || !IsInsideTree() || IsQueuedForDeletion()) return;
        if (Baked)
        {
            if (!HasBakedFace) MarkFaceDirty();
            return;
        }
        _bakeVp = new SubViewport
        {
            TransparentBg = true,
            Disable3D = true,
            GuiDisableInput = true,
            RenderTargetUpdateMode = SubViewport.UpdateMode.Disabled,
            Size2DOverrideStretch = true,
            CanvasItemDefaultTextureFilter = Viewport.DefaultCanvasItemTextureFilter.LinearWithMipmaps,
        };
        AddChild(_bakeVp);
        RemoveChild(_face);
        _face.Theme = GetTree().Root.Theme; // a viewport does not pass its window's theme on
        _face.Position = new Vector2(BakeMargin, BakeMargin);
        _bakeVp.AddChild(_face);
        ApplyDim();
        ApplyCasting();
        MarkFaceDirty();
    }

    private void LeaveBaked()
    {
        if (_bakeVp is not { } vp) return;
        CancelBake();
        vp.RemoveChild(_face);
        _face.Theme = null;
        _face.Position = Vector2.Zero;
        AddChild(_face);
        MoveChild(_face, _quad.GetIndex() + 1);
        vp.QueueFree();
        _bakeVp = null;
        _quad.Visible = false;
        _quad.Texture = null;
        DropBaked();
        ApplyDim();
        ApplyCasting();
    }

    // The face's texture is this card's alone: released with the card, never left to a finalizer (#200).
    private void DropBaked()
    {
        if (_baked == null) return;
        BakedAlive--;
        BakedBytes -= TextureBytes(_baked);
        _baked.Dispose();
        _baked = null;
    }

    private void RequestRebake() => MarkFaceDirty();

    private void MarkFaceDirty()
    {
        if (!Baked || !IsInsideTree() || IsQueuedForDeletion()) return;
        _paintRevision++;
        // Render a plain frame or back immediately. The previous texture cannot draw or
        // become an afterimage, even if the new face has to wait behind other cards.
        _quad.Texture = _body.Texture;
        _quad.Position = Vector2.Zero;
        _quad.Size = Body;
        _quad.Visible = true;
        _needsCapture = true;
        QueueCapture();
    }

    private void QueueCapture()
    {
        if (!_needsCapture || _retirement != null || _pendingFace != null || !IsVisibleInTree()) return;
        _pendingFace = PendingFaces.AddLast(this);
        StartFrameWork();
    }

    private void CancelBake()
    {
        _paintRevision++;
        _needsCapture = false;
        if (_pendingFace == null) return;
        PendingFaces.Remove(_pendingFace);
        _pendingFace = null;
        StopFrameWorkIfIdle();
    }

    private static void StartFrameWork()
    {
        if (_working) return;
        _working = true;
        RenderingServer.FramePostDraw += AdvanceFrameWork;
    }

    private static void AdvanceFrameWork()
    {
        foreach (var (card, revision) in Capturing)
            if (IsInstanceValid(card) && revision == card._paintRevision && !card.IsQueuedForDeletion())
                card.OnBaked();
        Capturing.Clear();

        for (var i = 0; i < RetirementsPerFrame && Retiring.First is { } old; i++)
        {
            Retiring.RemoveFirst();
            old.Value._retirement = null;
            old.Value.QueueFree();
        }

        // Prepare next frame's render targets outside the renderer's drawing pass.
        while (Capturing.Count < CapturesPerFrame && PendingFaces.First is { } next)
        {
            var card = next.Value;
            card._pendingFace = null;
            PendingFaces.RemoveFirst();
            if (card.IsQueuedForDeletion() || !card.IsVisibleInTree()) continue;
            card._needsCapture = false;
            card.BeginCapture();
            Capturing.Add((card, card._paintRevision));
        }
        StopFrameWorkIfIdle();
    }

    private static void StopFrameWorkIfIdle()
    {
        if (!_working || Capturing.Count != 0 || PendingFaces.Count != 0 || Retiring.Count != 0) return;
        _working = false;
        RenderingServer.FramePostDraw -= AdvanceFrameWork;
    }

    private void BeginCapture()
    {
        var vp = _bakeVp!;
        // The face plus whatever hangs off it (a hand card's name tab sits over its top edge).
        var bounds = new Rect2(Vector2.Zero, _face.Size);
        foreach (var child in _face.GetChildren())
            if (child is Control { Visible: true } part)
                bounds = bounds.Merge(new Rect2(part.Position, part.Size * part.Scale));
        _bakeOrigin = bounds.Position.Floor() - new Vector2(BakeMargin, BakeMargin);
        _face.Position = -_bakeOrigin;
        var logical = bounds.End.Ceil() - _bakeOrigin + new Vector2(BakeMargin, BakeMargin);
        var size2d = new Vector2I(Mathf.CeilToInt(logical.X), Mathf.CeilToInt(logical.Y));
        if (vp.Size2DOverride != size2d) vp.Size2DOverride = size2d;
        var px = new Vector2I(Mathf.CeilToInt(logical.X * BakeScale), Mathf.CeilToInt(logical.Y * BakeScale));
        if (vp.Size != px) vp.Size = px;
        vp.RenderTargetUpdateMode = SubViewport.UpdateMode.Once;
    }

    // The baked texture with its mipmaps, plus the viewport's own render target (kept: resizing
    // a viewport to free it redraws its contents, which would re-bake every frame).
    private static long TextureBytes(ImageTexture t) => (long)(t.GetWidth() * t.GetHeight() * 4 * (4 / 3.0 + 1));

    private void OnBaked()
    {
        var vp = _bakeVp!;
        var start = Time.GetTicksUsec();
        // Disposed at once: an undisposed Image keeps its pixels until the GC runs, which a small
        // managed heap rarely does; at bake 3-4 (#39) that ran a gallery out of memory.
        using var rendered = vp.GetTexture();
        using var image = rendered.GetImage();
        if (image == null || image.IsEmpty()) { MarkFaceDirty(); return; }
        image.GenerateMipmaps();
        // A motion afterimage may still be using the previous texture.
        DropBaked();
        _baked = ImageTexture.CreateFromImage(image);
        BakedAlive++;
        BakedBytes += TextureBytes(_baked);
        PeakAlive = Math.Max(PeakAlive, BakedAlive);
        PeakBytes = Math.Max(PeakBytes, BakedBytes);
        Bakes++;
        BakeMs += (Time.GetTicksUsec() - start) / 1000.0;
        var logical = (Vector2)vp.Size2DOverride;
        _quad.Texture = _baked;
        _quad.Position = _bakeOrigin;
        _quad.Size = logical;
        _quad.Visible = true;
        UpdateBadges();
    }

    // The dim (and tapped's slight dim): on the quad when baked, on the face when drawn live.
    private void ApplyDim()
    {
        // A card the engine refuses (#52) is grey, not dimmed: no colour left at all.
        var b = _refused ? Tokens.RefusedBrightness : !_dim ? 1f : _slight ? Tokens.TappedBrightness : Tokens.DimBrightness;
        var s = _refused ? Tokens.RefusedSaturation : !_dim ? 1f : _slight ? Tokens.TappedSaturation : Tokens.DimSaturation;
        _quadMaterial.SetShaderParameter("brightness", Baked ? b : 1f);
        _quadMaterial.SetShaderParameter("saturation", Baked ? s : 1f);
        _material.SetShaderParameter("brightness", Baked ? 1f : b);
        _material.SetShaderParameter("saturation", Baked ? 1f : s);
        _frame.Modulate = Baked || !(_dim || _refused) ? Colors.White
            : _refused ? new Color(Tokens.RefusedBrightness, Tokens.RefusedBrightness, Tokens.RefusedBrightness)
            : _slight ? new Color(Tokens.TappedBrightness, Tokens.TappedBrightness, Tokens.TappedBrightness) : new Color(0.62f, 0.62f, 0.66f);
        _artRing.Modulate = _frame.Modulate;
    }

    // A spell being cast is held back a little (CR 601.2): on the quad when baked.
    private void ApplyCasting()
    {
        var c = _casting ? new Color(1, 1, 1, 0.82f) : Colors.White;
        _quad.SelfModulate = Baked ? c : Colors.White;
        _art.SelfModulate = _artRing.SelfModulate = _frame.SelfModulate = Baked ? Colors.White : c;
    }

    public override void _Ready()
    {
        MouseEntered += () => Hovered?.Invoke(this, true);
        MouseExited += () => Hovered?.Invoke(this, false);
    }

    public override void _GuiInput(InputEvent e)
    {
        if (Leaving) return;
        if (e is InputEventMouseButton { Pressed: true } mb && mb.ButtonIndex is MouseButton.Left or MouseButton.Right)
        {
            Clicked?.Invoke(this, mb.ButtonIndex);
            AcceptEvent();
        }
        // Enter acts on the focused card like a left click; Space stays the primary action.
        else if (e is InputEventKey { Pressed: true, Echo: false, Keycode: Godot.Key.Enter or Godot.Key.KpEnter })
        {
            Clicked?.Invoke(this, MouseButton.Left);
            AcceptEvent();
        }
    }

    /// <summary>Show <paramref name="face"/>: the cached image if there is one, else the text frame.</summary>
    public void SetFace(CardFace face)
    {
        if (face == Face) return;
        var previous = Face;
        Face = face;
        if (!PaintChanged(previous, face))
        {
            if (!face.IsHidden)
            {
                var labels = face.Source ?? face;
                if (_type.Text != labels.TypeLine) _type.Text = labels.TypeLine;
                if (_text.Text != labels.RulesText) _text.Text = labels.RulesText;
            }
            UpdateBadges();
            return;
        }
        // An ability with a known source draws that card (dimmed, under the ability's panel).
        var printed = face.Source ?? face;
        _name.Text = face.IsHidden ? "" : printed.Name;
        _cost.Text = printed.ManaCost;
        _costPips.SetCost(printed.ManaCost);
        _type.Text = printed.TypeLine;
        _text.Text = printed.RulesText;
        if (face.IsHidden) FitBigName();
        _full.Visible = !face.IsHidden;
        _compact.Visible = face.IsHidden;
        _body.Texture = face.IsHidden ? Paints.CardBack(Canonical, Tokens.FrameRadius / Canonical.X)
            : Paints.FrameBody(printed.Tint, new Vector2(Canonical.X, FrameHeight));
        // The preview's frame height counts the name bar. Clipped, the label's minimum height is the
        // one FitName gives it, not what autowrap reports before the label has its width.
        if (_preview)
        {
            _name.ClipText = true;
            _name.CustomMinimumSize = new Vector2(0, Mathf.Ceil(_name.GetThemeFont("font").GetHeight(_nameSize)));
        }
        UpdateFrameParts();
        UpdateArtWindow();
        CallDeferred(MethodName.FitName); // after the cost pips have their size
        CallDeferred(MethodName.FitType);
        if (_imageName != printed.ImageName)
        {
            _imageName = printed.ImageName;
            _art.Texture = null;
            _artSource = null;
            _art.Visible = false;
            if (_preview) UpdateFrameParts();
            _artRing.Visible = false;
            _frame.Visible = true;
            UpdateShadow();
            if (printed.ImageName is { } name && CardImages.Instance?.Get(name, OnImage) is { } tex) ShowArt(tex);
        }
        MarkFaceDirty();
        UpdateBadges();
    }

    private bool PaintChanged(CardFace before, CardFace after)
    {
        if (before.IsHidden != after.IsHidden) return true;
        if (after.IsHidden) return false;
        // The rest of CardFace describes live badges, interaction or the hover preview.
        static (string, string, string?, string?, string?, FrameTint) Printed(CardFace face, bool type, bool rules) =>
            (face.Name, face.ManaCost, type ? face.TypeLine : null, rules ? face.RulesText : null, face.ImageName, face.Tint);
        var roomy = _preview || _zone == BoardZone.Modal;
        var rules = roomy || _zone == BoardZone.Stack;
        return Printed(before.Source ?? before, roomy, rules) != Printed(after.Source ?? after, roomy, rules)
            || (before.Source != null || after.Source != null)
                && (before.Source == null || after.Source == null
                    || (before.Name, before.TypeLine, before.RulesText) != (after.Name, after.TypeLine, after.RulesText))
            || PlaqueInTypeBar && (before.PowerToughness, before.Loyalty, before.CurrentLoyalty, before.Counters)
                != (after.PowerToughness, after.Loyalty, after.CurrentLoyalty, after.Counters);
    }

    private void OnImage(string name, Texture2D texture)
    {
        if (IsInstanceValid(this) && !Leaving && !Face.IsHidden && name == _imageName) ShowArt(texture);
    }

    private void ShowArt(Texture2D texture)
    {
        _artSource = texture;
        _art.Texture = ArtTexture(texture);
        _art.Visible = true;
        SetFrameHeight(Body.Y); // an image is the card as printed: no grown frame
        UpdateBadges();
        _artRing.Visible = true;
        _frame.Visible = false;
        UpdateShadow();
        var glow = GlowKind;
        _glowKind = (CardGlow)(-2); // redo the glow for the image's corners
        SetLook(glow, _dim, _slight);
        UpdateBadges();
        if (_handStrip != null) SetStrip(_handStrip, _handCostCovered);
        MarkFaceDirty();
    }

    private (string? Tag, CardGlow Colour, string? Pile, bool Tapped, bool Trim)? _badges;

    /// <summary>The badges round the card: current P/T, counters, a tag and a pile count. <paramref name="pile"/>:
    /// the count ("" for a card on its own); null draws no token or tapped mark (behind a pile, off the board).
    /// <paramref name="trimTag"/>: a tag of any length (a chosen card name) is cut to the card's width.</summary>
    public void SetBadges(string? tag, CardGlow tagColour, string? pile, bool trimTag = false)
    {
        var key = (tag, tagColour, pile, CompactTile && Card?.Tapped == true, trimTag);
        if (_badges == key) return;
        _badges = key;
        _tag.Text = tag ?? "";
        _tagPill.Visible = tag != null;
        _tag.ClipText = trimTag;
        _tag.TextOverrunBehavior = trimTag ? TextServer.OverrunBehavior.TrimEllipsis : TextServer.OverrunBehavior.NoTrimming;
        _tag.CustomMinimumSize = Vector2.Zero;
        var colour = tagColour switch
        {
            CardGlow.Blocking => Tokens.Green,
            CardGlow.Attacking => Tokens.Ember,
            CardGlow.Selectable or CardGlow.Chosen => Tokens.Cyan,
            CardGlow.Playable => Tokens.Gold,
            _ => Tokens.TextSoft,
        };
        _tagPill.SelfModulate = colour;
        _count.Text = pile ?? "";
        _countPill.Visible = !string.IsNullOrEmpty(pile);
        UpdateBadges();
    }

    // A clipped label asks for no width of its own: give it its text's, up to the card's width on
    // screen, so two neighbours' names never run into each other.
    private void FitTag(float cardWidth, float k)
    {
        var text = _tag.GetThemeFont("font").GetStringSize(_tag.Text, fontSize: _tag.GetThemeFontSize("font_size")).X;
        var padding = _tagPill.GetThemeStylebox("panel").GetMinimumSize().X;
        var room = (cardWidth * _scale + Tokens.ChosenNameOverhang) / (k * _scale);
        var width = new Vector2(Mathf.Min(Mathf.Ceil(text) + 1, room - padding), 0);
        if (_tag.CustomMinimumSize == width) return;
        _tag.CustomMinimumSize = width;
        _tagPill.ResetSize();
    }

    /// <summary>The count drawn on a pile ("×4", "3 of 7"), or "" (audit, scenarios).</summary>
    public string PileLabel => _countPill.Visible ? _count.Text : "";

    /// <summary>The P/T plaque when it is shown (audit).</summary>
    public Control? PlaqueBadge => _ptBadge.Visible ? _ptBadge : null;

    /// <summary>A creature planeswalker's loyalty shield when it is shown (#35; audit).</summary>
    public Control? LoyaltyBadge => _loyaltyBadge.Visible ? _loyaltyBadge : null;

    /// <summary>The rules text box in the card's own (canonical) coordinates when it is shown (audit).</summary>
    public Rect2? RulesTextBox
    {
        get
        {
            if (_textBox == null || !_textBox.IsVisibleInTree() || _text.Text.Length == 0) return null;
            var r = _textBox.GetGlobalRect();
            return new Rect2(r.Position - _frame.GetGlobalRect().Position, r.Size);
        }
    }

    /// <summary>The P/T plaque's text: a creature's P/T, or a planeswalker's printed loyalty.</summary>
    private string? Plaque => Face.PowerToughness ?? Face.CurrentLoyalty?.ToString()
        ?? (Face.Loyalty is int l && Face.Counters == null ? l.ToString() : null);

    /// <summary>A painted (no image) modal tile or preview shows P/T in its type bar.</summary>
    private bool PlaqueInTypeBar => (_zone is BoardZone.Modal || _preview) && !_art.Visible && _typeBar?.Visible == true;

    private void UpdateBadges()
    {
        // The P/T plaque is always on a creature (image or painted frame, tapped or not); a
        // planeswalker shows its printed loyalty there (current loyalty is in the counters).
        var plaque = Plaque;
        _pt.Text = plaque ?? "";
        // Loyalty always reads as the same shield (#35): a walker's plaque, or beside a creature's P/T.
        _ptBadge.ThemeTypeVariation = Face.PowerToughness == null && plaque != null && Face.Loyalty != null ? V.LoyaltyPanel : V.BadgePanel;
        // The preview of a real image shows the card as printed; the panel's "Now 3/2 (printed
        // 2/2)" line says when the current values differ, so no plaque over the printed box. A
        // painted modal tile or preview carries it in the type bar instead (#26).
        // #30: no plaque on the stack (a spell is not a creature yet; its P/T is in its text and
        // the preview, and the plaque would cover the stack card's rules text). A plaque or counter
        _ptBadge.Visible = plaque != null && !(_preview && _art.Visible) && !PlaqueInTypeBar && _zone is not (BoardZone.Stack or BoardZone.Fan or BoardZone.Command);
        // #35: a creature planeswalker's loyalty is a shield just left of its P/T plaque.
        _loyalty.Text = Face.CurrentLoyalty?.ToString() ?? "";
        _loyaltyBadge.Visible = Face.LoyaltyBesidePlaque && _ptBadge.Visible && _zone != BoardZone.Modal;
        _counters.Text = Face.Counters ?? "";
        _counterBadge.Visible = Face.Counters != null;
        _levels.Text = Face.StationLevels ?? "";
        // Not on the enlarged card, which has no room beside its text and says it in the note under it.
        _levelsBadge.Visible = Face.StationLevels != null && !_preview && _zone is not (BoardZone.Stack or BoardZone.Fan or BoardZone.Command);
        // Badges keep a readable size when the card is scaled down, and stay upright: each is
        // anchored to a corner of the card's on-screen (rotated) bounding box and counter-rotated.
        _badgeRotation = Rotation;
        var k = Mathf.Clamp(1f / _scale, 1f, 2.2f);
        var cos = Mathf.Abs(Mathf.Cos(Rotation));
        var sin = Mathf.Abs(Mathf.Sin(Rotation));
        var body = Body;
        var half = new Vector2(body.X * cos + body.Y * sin, body.X * sin + body.Y * cos) / 2;
        // On the board the plaque hangs off the corner; on a modal tile it sits inside the corner,
        // over the printed P/T box, so the next tile in the row never covers it (#26).
        if (_zone == BoardZone.Modal) Place(_ptBadge, new Vector2(half.X - Tokens.ModalPlaqueInset, half.Y - Tokens.ModalPlaqueInset), new Vector2(1, 1), 1f);
        else Place(_ptBadge, new Vector2(half.X + 6, half.Y + 8), new Vector2(1, 1), k);
        if (_loyaltyBadge.Visible)
        {
            var plaqueWidth = _ptBadge.GetCombinedMinimumSize().X * k;
            Place(_loyaltyBadge, new Vector2(half.X + 6 - plaqueWidth - Tokens.LoyaltyGap * k, half.Y + 8), new Vector2(1, 1), k);
        }
        Place(_counterBadge, new Vector2(0, -half.Y - 6), new Vector2(0.5f, 1), k);
        if (_tag.ClipText) FitTag(half.X * 2, k);
        // A compact tile's row sits right on the row below it: its chosen name stays inside the tile.
        if (_tag.ClipText && CompactTile) Place(_tagPill, new Vector2(0, half.Y - 2), new Vector2(0.5f, 1), k);
        else Place(_tagPill, new Vector2(0, half.Y + 14), new Vector2(0.5f, 0), k);
        // #52: a refused hand card's mark hangs over its top-left corner, on the strip that shows
        // when the next card covers it (its foot, where a tag goes, is under the window's edge).
        _refusedMark.Visible = _refused && _zone == BoardZone.Hand;
        Place(_refusedMark, new Vector2(-half.X + Tokens.RefusedMarkInset, -half.Y + Tokens.RefusedMarkDrop), new Vector2(0.5f, 1), Mathf.Min(k, 1.4f));
        // #187: a commander is marked wherever it shows: the bottom-left corner, and in the hand,
        // whose foot is under the window's edge, the top-left (beside a refusal's mark). Not in the
        // command zone, which says it itself.
        _commanderMark.Visible = Face.IsCommander && !_preview && _zone != BoardZone.Command;
        var inHand = _zone == BoardZone.Hand;
        Place(_commanderMark, inHand
                ? new Vector2(-half.X + Tokens.RefusedMarkInset + (_refusedMark.Visible ? Tokens.RefusedMarkSize : 0), -half.Y + Tokens.RefusedMarkDrop)
                : new Vector2(-half.X + 2, half.Y - 2),
            inHand ? new Vector2(0.5f, 1) : new Vector2(0.25f, 0.75f), Mathf.Min(k, _zone == BoardZone.Hand ? 1.4f : 2.2f));
        // #267: something an effect added (a keyword, an ability): a blue plus above the top-left corner. Not on
        // a hand card (only permanents have added text), the stack, the fan or the preview (which lists it).
        _addedMark.Visible = Face.Added.Count > 0 && !_preview && _zone is not (BoardZone.Stack or BoardZone.Fan or BoardZone.Command or BoardZone.Hand);
        Place(_addedMark, new Vector2(-half.X + 2, -half.Y + 2), new Vector2(0, 1), Mathf.Min(k, 1.6f));
        // The front of an identical pile carries its label.
        var showPileBadges = !Face.IsToken || _badges is not { Pile: null };
        _tokenBadge.Visible = _zone == BoardZone.Battlefield && !_preview && Face.HasTokenLabel && showPileBadges;
        _tapMark.Visible = CompactTile && Card is { Tapped: true } && showPileBadges;
        // In the bottom-right corner of the art window (a two-line name runs on the left and the cost
        // sits at the top right), at a fixed screen size, smaller only when the window is shorter.
        // On a compact token, the label gets the upper half of the art window. Leave the lower
        // half for the pile count and the tap mark even when both are visible.
        var compactToken = CompactTile && _tokenBadge.Visible;
        var artTop = compactToken
            ? Mathf.Max(Tokens.CompactNameBar, _full.Position.Y + _nameBar.Size.Y)
            : Tokens.CompactNameBar;
        var artHeight = body.Y - artTop;
        var bottomBadgeRoom = compactToken ? Mathf.Max(1, artHeight / 2 - Tokens.TokenBadgeGap) : artHeight * 0.92f;
        Place(_tapMark, new Vector2(half.X - 3, half.Y - 3), new Vector2(1, 1),
            Mathf.Min(1f / _scale, bottomBadgeRoom / Tokens.TapMarkSize));
        // The pile count sits on the top-right corner, above the name bar (mockup: a brass "×2").
        // A compact tile's row sits right against the creature row's plaques, so its count stays
        // inside the tile's bottom-left corner, over the art window (the tap mark has the right).
        var countScale = Mathf.Min(k, Tokens.CountPillMaxScale);
        if (compactToken && _countPill.Visible)
            countScale = Mathf.Min(countScale, bottomBadgeRoom / _countPill.GetCombinedMinimumSize().Y);
        if (CompactTile) Place(_countPill, new Vector2(-half.X + 3, half.Y - 3), new Vector2(0, 1), countScale);
        else Place(_countPill, new Vector2(half.X - 4, -half.Y + 3), new Vector2(0.5f, 1), countScale);
        UpdateUprightName(k, half);
        if (_tokenBadge.Visible)
        {
            var y = half.Y * Tokens.TokenBadgeDrop;
            var scale = k;
            if (compactToken)
            {
                y = artTop + artHeight / 4 - half.Y;
                scale = Mathf.Min(k, bottomBadgeRoom / _tokenBadge.GetCombinedMinimumSize().Y);
            }
            else if (_uprightName.Visible)
            {
                // Centre the tapped name and token marker together inside the turned card.
                var gap = Tokens.TokenBadgeGap * k;
                _uprightName.Position += new Vector2(0, (_tokenBadge.GetCombinedMinimumSize().Y * k + gap) / 2).Rotated(-Rotation);
                y = -(_uprightName.Size.Y * k + gap) / 2;
            }
            Place(_tokenBadge, new Vector2(0, y), new Vector2(0.5f, 0.5f), scale);
        }
        PlaceLevels(k, half, countScale);
        UpdateAbilityPanel(Mathf.Clamp(1f / _scale, 1f, 1.6f));
    }

    // A station permanent's levels (CR 722.2a) sit inside its lower left, clear of the cards around it and of
    // the card's other marks: above the P/T plaque, a commander's crown and a token's label, and on a compact
    // tile, which has no height for that, to the right of the crown and the pile count.
    private void PlaceLevels(float k, Vector2 half, float countScale)
    {
        var x = -half.X + 2;
        var foot = _ptBadge.Visible ? half.Y + 8 - _ptBadge.GetCombinedMinimumSize().Y * k - 1 : half.Y - 2;
        // The crown's pivot is a quarter in from its left and a quarter up from its foot.
        var crown = _commanderMark.Visible ? Tokens.CommanderMarkSize * Mathf.Min(k, 2.2f) * 0.75f : 0;
        if (CompactTile)
        {
            if (_commanderMark.Visible) x += crown + 1;
            if (_countPill.Visible) x = Mathf.Max(x, -half.X + 5 + _countPill.GetCombinedMinimumSize().X * countScale);
        }
        else
        {
            if (_commanderMark.Visible) foot = Mathf.Min(foot, half.Y - 3 - crown);
            if (_tokenBadge.Visible)
                foot = Mathf.Min(foot, half.Y * Tokens.TokenBadgeDrop - _tokenBadge.GetCombinedMinimumSize().Y * k / 2 - 1);
        }
        Place(_levelsBadge, new Vector2(x, foot), new Vector2(0, 1), Mathf.Min(k, 1.3f));
    }

    // Anchor a badge's pivot (a fraction of its size) at an on-screen offset from the card's
    // centre, upright whatever the card's rotation.
    private void Place(Control badge, Vector2 visualOffset, Vector2 pivot, float scale)
    {
        if (!badge.Visible) return;
        badge.ResetSize();
        var size = badge.GetCombinedMinimumSize();
        badge.Size = size;
        badge.PivotOffset = size * pivot;
        badge.Scale = new Vector2(scale, scale);
        badge.Rotation = -Rotation;
        var local = Body / 2 + visualOffset.Rotated(-Rotation);
        badge.Position = local - size * pivot;
    }

    /// <summary>A card the engine refuses (#52, <see cref="Majik.Client.Ui.Board.RefusedCard"/>): drawn
    /// grey whatever the prompt, until this is cleared.</summary>
    public void SetRefused(bool refused)
    {
        if (_refused == refused) return;
        _refused = refused;
        ApplyDim();
        UpdateBadges();
    }

    /// <summary>The card is drawn refused (audit, tests).</summary>
    public bool IsRefused => _refused;

    /// <summary>A refused hand card's mark when it is shown (audit).</summary>
    public Control? RefusedMarkBadge => _refusedMark.Visible ? _refusedMark : null;

    /// <summary>Glow and dimming (colour meaning is fixed, see <see cref="CardGlow"/>).</summary>
    public void SetLook(CardGlow glow, bool dim, bool slight = false)
    {
        if (_dim != dim || _slight != slight)
        {
            _dim = dim;
            _slight = slight;
            ApplyDim();
            UpdateFocusable();
        }
        if (glow == _glowKind) return;
        _glowKind = glow;
        UpdateFocusable();
        _pulse?.Kill();
        _pulse = null;
        _glow.Modulate = Colors.White;
        if (glow == CardGlow.None)
        {
            _glow.Visible = false;
            return;
        }
        var (ring, halo) = glow switch
        {
            CardGlow.Playable => (Tokens.Gold, Tokens.GoldGlow),
            CardGlow.Selectable => (Tokens.Cyan, Tokens.CyanGlow),
            CardGlow.Chosen => (Tokens.CyanBright, Tokens.CyanGlow with { A = 0.85f }),
            CardGlow.Attacking => (Tokens.Ember, Tokens.EmberGlow),
            _ => (Tokens.Green, Tokens.GreenGlow),
        };
        _glowRing = ring;
        var ringWidth = Mathf.Clamp(Mathf.RoundToInt(Tokens.RingWidth / _scale), 3, 6);
        var radius = _art.Visible ? Canonical.X * Tokens.CardCornerFraction : Tokens.FrameRadius;
        // A crisp ring and a wide halo (mockup: 0 0 0 3px ring, 0 0 34px 8px halo).
        _glow.AddThemeStyleboxOverride("panel", Paints.Glow(ring, halo, radius, ringWidth,
            glow == CardGlow.Chosen ? Tokens.GlowSize + 10 : Tokens.GlowSize, Tokens.GlowSpread));
        _glow.Visible = true;
        if (!ReduceMotion && glow is CardGlow.Playable or CardGlow.Selectable)
        {
            _pulse = CreateTween().SetLoops();
            _pulse.TweenProperty(_glow, "modulate:a", 0.6f, Tokens.PulseSeconds / 2).SetTrans(Tween.TransitionType.Sine);
            _pulse.TweenProperty(_glow, "modulate:a", 1f, Tokens.PulseSeconds / 2).SetTrans(Tween.TransitionType.Sine);
        }
    }

    /// <summary>Move to <paramref name="p"/> (in the parent's coordinates). Tweens when asked and
    /// motion is allowed; a move that arrives mid-tween snaps to the new state.</summary>
    public void MoveTo(Placement p, bool animate, bool glide = false)
    {
        if (animate && _target == p) return;
        _target = p;
        var s = p.Rect.Width / Canonical.X;
        var position = new Vector2(p.Rect.X, p.Rect.Y) - PivotOffset * (1 - s);
        var rotation = Mathf.DegToRad(p.RotationDegrees);
        var scale = new Vector2(s, s);
        SetScaleMode(s);
        _move?.Kill();
        _move = null;
        // A change mid-move retargets from where the card is now: never a jump.
        if (!animate || ReduceMotion || !IsInsideTree())
        {
            Position = position;
            Rotation = rotation;
            Scale = scale;
            return;
        }
        _move = CreateTween().SetParallel().SetTrans(Tween.TransitionType.Cubic).SetEase(Tween.EaseType.Out);
        _move.TweenProperty(this, "position", position, Tokens.MoveSeconds);
        _move.TweenProperty(this, "rotation", rotation, Tokens.MoveSeconds);
        _move.TweenProperty(this, "scale", scale, Tokens.MoveSeconds);
    }

    private void SetScaleMode(float s)
    {
        if (Mathf.IsEqualApprox(s, _scale)) return;
        _scale = s;
        ApplyTextScale();
        if (_bottomStrip) SetBottomStrip(_stripText.Text);
        else if (_handStrip.HasValue) SetStrip(_handStrip, _handCostCovered);
        if (!_art.Visible || _bottomStrip || Face.Source != null) MarkFaceDirty();
        var glow = _glowKind;
        _glowKind = (CardGlow)(-1);
        SetLook(glow == (CardGlow)(-1) ? CardGlow.None : glow, _dim, _slight);
        UpdateBadges();
    }

    /// <summary>Fade in where it stands (a card that just appeared).</summary>
    public void FadeIn()
    {
        if (ReduceMotion) return;
        Modulate = new Color(1, 1, 1, 0);
        var t = CreateTween();
        t.TweenProperty(this, "modulate:a", 1f, Tokens.MoveSeconds);
    }

    /// <summary>Remove paint and input now, then free the card's controls under the frame budget.</summary>
    internal void Retire()
    {
        if (_retirement != null || IsQueuedForDeletion()) return;
        Hide();
        Leaving = true;
        MouseFilter = MouseFilterEnum.Ignore;
        SetProcess(false);
        CancelBake();
        _retirement = Retiring.AddLast(this);
        StartFrameWork();
    }

    /// <summary>Leave the board: tween towards <paramref name="to"/> (or fade in place) and free.</summary>
    public void LeaveTo(Vector2? to)
    {
        Leaving = true;
        MouseFilter = MouseFilterEnum.Ignore;
        if (ReduceMotion)
        {
            Retire();
            return;
        }
        _move?.Kill();
        _target = null;
        _castPulse?.Kill();
        if (Countered)
        {
            // A bright flash, then a fade where it stands (under 250 ms).
            var f = CreateTween();
            f.TweenProperty(this, "modulate", new Color(1.8f, 1.6f, 1.4f, 1f), 0.07);
            f.TweenProperty(this, "modulate", new Color(1, 1, 1, 0), 0.17);
            f.TweenCallback(Callable.From(Retire));
            Freeze(f, 0.07);
            return;
        }
        var t = CreateTween().SetParallel().SetTrans(Tween.TransitionType.Cubic).SetEase(Tween.EaseType.In);
        if (to is { } target)
        {
            t.TweenProperty(this, "position", target - PivotOffset, Tokens.MoveSeconds * 1.25);
            t.TweenProperty(this, "scale", new Vector2(0.25f, 0.25f), Tokens.MoveSeconds * 1.25);
        }
        t.TweenProperty(this, "modulate:a", 0f, Tokens.MoveSeconds * 1.25);
        t.Chain().TweenCallback(Callable.From(Retire));
    }
}
