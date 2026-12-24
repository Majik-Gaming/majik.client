using Godot;
using FileAccess = Godot.FileAccess;
using static Majik.Client.Game.Theme.Tokens;
using GTheme = Godot.Theme;

namespace Majik.Client.Game.Theme;

/// <summary>
/// Builds the one <see cref="Godot.Theme"/> resource the whole client uses, from
/// <see cref="Tokens"/>. Controls pick a look with <see cref="Control.ThemeTypeVariation"/>
/// (the names in <see cref="V"/>), never with per-node overrides.
/// <para>Fonts: drop the SIL OFL files listed in <see cref="FontFiles"/> into
/// <c>game/assets/fonts/</c> and they are used; until then Godot's default font is used.</para>
/// </summary>
public static class NightglassTheme
{
    /// <summary>Theme type variation names.</summary>
    public static class V
    {
        public const string Eyebrow = "Eyebrow";
        public const string Hero = "HeroLabel";
        public const string Title = "TitleLabel";
        public const string ResultTitle = "ResultLabel";
        public const string ResultDefeat = "ResultDefeatLabel";
        public const string ResultDraw = "ResultDrawLabel";
        public const string Line = "LineLabel";
        public const string DamageNumber = "DamageNumberLabel";
        public const string Heading = "HeadingLabel";
        public const string ModalTitle = "ModalTitleLabel";
        public const string Sub = "SubLabel";
        public const string Muted = "MutedLabel";
        public const string Small = "SmallLabel";
        public const string Warning = "WarningLabel";
        public const string Added = "AddedLabel";
        public const string AddedRich = "AddedRichText";
        public const string Life = "LifeLabel";
        public const string Badge = "BadgeLabel";
        public const string CardName = "CardNameLabel";
        public const string CardText = "CardTextLabel";
        public const string CardCost = "CardCostLabel";
        public const string CardType = "CardTypeLabel";
        public const string CardBig = "CardBigLabel";
        public const string Tag = "TagLabel";
        public const string DeckName = "DeckNameLabel";

        public const string Primary = "PrimaryButton";
        public const string Attack = "AttackButton";
        public const string DefenderChosen = "DefenderChosenButton";
        public const string Block = "BlockButton";
        public const string Secondary = "SecondaryButton";
        public const string NumberStep = "NumberStepButton";
        public const string Off = "OffButton";
        public const string Stop = "StopToggle";
        public const string Zone = "ZoneButton";
        /// <summary>A zone pile with cards you may cast from it (flashback, from exile).</summary>
        public const string ZoneLit = "ZoneLitButton";
        /// <summary>A zone pile holding legal picks of a target or card-choice prompt (#92): cyan.</summary>
        public const string ZoneTarget = "ZoneTargetButton";
        public const string Row = "RowButton";
        public const string Tile = "TileButton";
        public const string Chip = "ChipButton";
        public const string ChipSmall = "ChipSmallButton";
        /// <summary>A chip with little room beside its word: the deck builder's filters.</summary>
        public const string Filter = "FilterButton";
        public const string Destructive = "DestructiveButton";
        public const string Icon = "IconButton";
        public const string Count = "CountLineEdit";
        public const string StopNowYours = "StopNowYoursToggle";
        public const string StopNowTheirs = "StopNowTheirsToggle";
        public const string LifeRing = "LifeRingButton";
        /// <summary>A large count (game over), in Inter lining figures (#31).</summary>
        public const string Numeral = "NumeralLabel";
        /// <summary>The number being chosen (X, a damage division), in Inter lining figures (#31).</summary>
        public const string NumeralBig = "NumeralBigLabel";

        public const string Glass = "GlassPanel";
        public const string Log = "LogPanel";
        public const string Info = "InfoPanel";
        public const string Well = "WellPanel";
        public const string BadgePanel = "BadgePanel";
        /// <summary>A creature planeswalker's loyalty shield beside its P/T plaque (#35).</summary>
        public const string LoyaltyPanel = "LoyaltyPanel";
        /// <summary>A card's ability menu, anchored beside the card (#114).</summary>
        public const string MenuPanel = "MenuPanel";
        public const string TextFrame = "TextFramePanel";
        public const string Pill = "PillPanel";
        public const string FrameBar = "FrameBarPanel";
        public const string FrameText = "FrameTextPanel";
    }

    /// <summary>Optional font files (SIL OFL) looked for under <c>res://assets/fonts/</c>.</summary>
    public static readonly string[] FontFiles =
        ["Inter-Regular.ttf", "Inter-SemiBold.ttf", "Marcellus-Regular.ttf", "MarcellusSC-Regular.ttf"];

    /// <summary>The pip letters' font (mockup: font 700 10px Inter); null before the theme is built.</summary>
    public static Font? PipFont { get; private set; }

    /// <summary>The hover preview's theme (#77): the root theme with every font an MSDF copy, so the
    /// preview card's text stays sharp at any scale (a mipmapped dynamic font is rasterised at its
    /// font size and magnified as a bitmap when the card is scaled up). Board cards keep the root
    /// theme. Null before <see cref="Build"/>.</summary>
    public static GTheme? PreviewTheme { get; private set; }

    /// <summary>The pip letters' font in the preview: an MSDF copy of <see cref="PipFont"/> (#77).</summary>
    public static Font? PreviewPipFont { get; private set; }

    public static GTheme Build()
    {
        var t = new GTheme { DefaultFontSize = FontUi };
        var ui = LoadFont("Inter-Regular.ttf");
        var uiBold = LoadFont("Inter-SemiBold.ttf") ?? ui;
        PipFont = uiBold;
        var serif = LoadFont("Marcellus-Regular.ttf");
        var serifSc = LoadFont("MarcellusSC-Regular.ttf") ?? serif;
        if (ui != null) t.DefaultFont = ui;
        Font? caps = serifSc == null ? null : new FontVariation { BaseFont = serifSc, SpacingGlyph = 1 };
        // #31: large numerals (life totals, game-over counts) in Inter: Marcellus's zero reads as a
        // capital O. Lining tabular figures (OpenType tnum), so digits line up and do not jitter.
        Font? numerals = uiBold == null ? null : new FontVariation
        {
            BaseFont = uiBold,
            OpentypeFeatures = new Godot.Collections.Dictionary { [TextServerManager.GetPrimaryInterface().NameToTag("tnum")] = 1 },
        };

        // ── Labels ───────────────────────────────────────────────────────
        t.SetColor("font_color", "Label", Text);
        t.SetColor("font_shadow_color", "Label", new Color(0, 0, 0, 0));
        Label(t, V.Eyebrow, Brass, 14, caps);
        Label(t, V.Hero, Text, FontHero, serif);
        Label(t, V.Title, Text, FontTitle, serif);
        // The glow behind the word is a soft halo the screen paints (a label shadow cannot blur).
        foreach (var (name, ink) in new[] { (V.ResultTitle, VictoryInk), (V.ResultDefeat, DefeatInk), (V.ResultDraw, DrawInk) })
            Label(t, name, ink, FontResult, caps);
        Label(t, V.Line, Text, 15, null);
        Label(t, V.Heading, Text, FontHeading, serif);
        t.SetColor("font_shadow_color", V.Heading, new Color(0, 0, 0, 0.7f));
        t.SetConstant("shadow_offset_y", V.Heading, 2);
        Label(t, V.ModalTitle, Text, FontModalTitle, serif);
        Label(t, V.Sub, TextSub, FontUi, null);
        Label(t, V.Muted, TextFaint, FontBodyMin, null);
        Label(t, V.Small, TextSoft, FontBodyMin, null);
        Label(t, V.Warning, Danger, FontUi, uiBold);
        Label(t, V.Added, Added, FontBodyMin, null);
        t.SetTypeVariation(V.AddedRich, "RichTextLabel");
        t.SetColor("default_color", V.AddedRich, Added);
        Label(t, V.Life, Text, FontLife, numerals);
        Label(t, V.Numeral, Text, FontModalTitle, numerals);
        Label(t, V.NumeralBig, Text, FontTitle, numerals);
        Label(t, V.Badge, Rgb(0xfff6e6), 16, numerals);
        // The painted frame (mockup .nm): Marcellus name, Inter type line and rules text.
        Label(t, V.CardName, FrameInk, 13, serif);
        Label(t, V.CardCost, Brass, 12, uiBold);
        Label(t, V.CardType, TextSoft, 12, null);
        Label(t, V.CardText, FrameInk, 11, null);
        Label(t, V.CardBig, Text, 22, serif);
        Label(t, V.Tag, Rgb(0x2a0f06), 13, caps);
        Label(t, V.DeckName, Text, DeckNameSize, serif);
        Label(t, V.DamageNumber, DamageNumberInk, DamageNumberSize, numerals);
        t.SetColor("font_outline_color", V.DamageNumber, DamageNumberOutlineInk);
        t.SetConstant("outline_size", V.DamageNumber, DamageNumberOutline);

        t.SetColor("default_color", "RichTextLabel", TextSoft);
        t.SetFontSize("normal_font_size", "RichTextLabel", FontBodyMin);
        t.SetFontSize("bold_font_size", "RichTextLabel", FontBodyMin);
        if (uiBold != null) t.SetFont("bold_font", "RichTextLabel", uiBold);

        // ── Buttons (#28): every variant is one ButtonBox look (Tokens.Buttons) ──
        Font? buttonCaps = serifSc == null ? null : new FontVariation { BaseFont = serifSc, SpacingGlyph = 2 };
        // Default Button = the small glass pill (Cancel, Back and the other quiet actions).
        Skin(t, "Button", Tokens.Buttons.Small, TextSoft, 12, 16, ui, CapHeightInter);
        Skin(t, V.Destructive, Tokens.Buttons.Destructive, TextSoft, 12, 16, ui, CapHeightInter);
        Skin(t, V.Secondary, Tokens.Buttons.Secondary, Text, 15, 22, ui, CapHeightInter);
        t.SetTypeVariation(V.NumberStep, V.Secondary);
        t.SetFontSize("font_size", V.NumberStep, Tokens.NumberStepFontSize);
        Skin(t, V.Off, Tokens.Buttons.Off, TextFaint, 15, 22, ui, CapHeightInter);
        Skin(t, V.Stop, Tokens.Buttons.Stop, TextMuted, 11, 12, ui, CapHeightInter, toggle: true);
        Skin(t, V.StopNowYours, Tokens.Buttons.StopNowYours, Gold, 11, 12, ui, CapHeightInter, toggle: true);
        Skin(t, V.StopNowTheirs, Tokens.Buttons.StopNowTheirs, Ember, 11, 12, ui, CapHeightInter, toggle: true);
        Skin(t, V.Zone, Tokens.Buttons.Zone, TextSoft, 11, 10, ui, CapHeightInter);
        Skin(t, V.ZoneLit, Tokens.Buttons.ZoneLit, Gold, 11, 10, ui, CapHeightInter);
        Skin(t, V.ZoneTarget, Tokens.Buttons.ZoneTarget, Cyan, 11, 10, ui, CapHeightInter);
        Skin(t, V.Row, Tokens.Buttons.Row, Text, 14, 18, ui, CapHeightInter, padV: 12);
        Skin(t, V.Tile, Tokens.Buttons.Tile, Text, 20, 16, serif, CapHeightMarcellus, padV: 16, toggle: true);
        Skin(t, V.Chip, Tokens.Buttons.Chip, TextSoft, 13, 16, ui, CapHeightInter, toggle: true);
        Skin(t, V.ChipSmall, Tokens.Buttons.ChipSmall, TextSoft, 12, 12, ui, CapHeightInter);
        Skin(t, V.Filter, Tokens.Buttons.Chip, TextSoft, 12, 7, ui, CapHeightInter, toggle: true);
        Skin(t, V.Icon, Tokens.Buttons.Icon, TextSoft, 12, 10, ui, CapHeightInter);
        Skin(t, V.Primary, Tokens.Buttons.Primary, TextOnGold, FontPrimary, 28, buttonCaps, CapHeightMarcellus, lit: true);
        Skin(t, V.Attack, Tokens.Buttons.Combat, TextOnEmber, FontPrimary, 28, buttonCaps, CapHeightMarcellus, lit: true);
        // The defender the next creature goes at (CR 508.1b): the attack ember, at a chip's size.
        Skin(t, V.DefenderChosen, Tokens.Buttons.Combat, TextOnEmber, 13, 16, ui, CapHeightInter, lit: true);
        Skin(t, V.Block, Tokens.Buttons.Block, TextOnGreen, FontPrimary, 28, buttonCaps, CapHeightMarcellus, lit: true);
        // The life sphere: PlayerPlate gives it its look (its ring and glow follow the prompt).
        Skin(t, V.LifeRing, Tokens.Buttons.Life(true, Rgb(0xb8894a), 2, null), Text, FontLife, 0, numerals, CapHeightInter);
        foreach (var c in new[] { "font_hover_color", "font_pressed_color", "font_hover_pressed_color", "font_disabled_color" })
            t.SetColor(c, V.LifeRing, Text);
        // Toggles that are on keep their label bright.
        foreach (var type in new[] { V.Stop, V.Chip, V.ChipSmall, V.Filter, V.Tile })
        {
            t.SetColor("font_pressed_color", type, Text);
            t.SetColor("font_hover_pressed_color", type, Text);
        }
        // ── Panels ───────────────────────────────────────────────────────
        t.SetStylebox("panel", "PanelContainer", new StyleBoxEmpty());
        Panel(t, V.Glass, Box(SurfaceStrong, new Color(1f, 0.886f, 0.667f, 0.3f), 1, 20, new Color(0, 0, 0, 0.7f), 40), 28);
        Panel(t, V.Log, Box(Surface, new Color(1f, 0.886f, 0.667f, 0.22f), 1, 12), LogMargin);
        Panel(t, V.Info, Box(new Color(0.024f, 0.039f, 0.071f, 0.7f), new Color(1f, 0.886f, 0.667f, 0.25f), 1, 12), 12);
        Panel(t, V.Well, Box(new Color(0, 0, 0, 0.18f), new Color(1f, 0.886f, 0.667f, 0.35f), 1, 14), 12);
        Panel(t, V.BadgePanel, Box(CardBack, new Color(1f, 0.886f, 0.667f, 0.7f), 1, 8, new Color(0, 0, 0, 0.6f), 6), 1, 8);
        // A shield: square shoulders, a rounded point (the loyalty frame's shape), cool ring.
        var shield = Box(Tokens.LoyaltyFill, Tokens.LoyaltyRing, 1, 0, new Color(0, 0, 0, 0.6f), 6);
        shield.CornerRadiusTopLeft = shield.CornerRadiusTopRight = Tokens.LoyaltyShoulder;
        shield.CornerRadiusBottomLeft = shield.CornerRadiusBottomRight = Tokens.LoyaltyPoint;
        Panel(t, V.LoyaltyPanel, shield, 1, 7);
        Panel(t, V.MenuPanel, Box(SurfaceStrong, BrassLineStrong, 1, 10, new Color(0, 0, 0, 0.6f), 18), 6);
        Panel(t, V.TextFrame, Box(Rgb(0x111925), new Color(1f, 0.886f, 0.667f, 0.55f), 2, 7), 7);
        Panel(t, V.Pill, Box(Brass, Brass, 0, 99), 1, 8);
        var bar = Box(FrameBar, FrameBar, 0, 7);
        Panel(t, V.FrameBar, bar, 4, 8);
        Panel(t, V.FrameText, Box(FrameBar with { A = 0.62f }, FrameBar, 0, 6), 5, 7);

        // ── Inputs ───────────────────────────────────────────────────────
        var field = Box(ButtonSurface, BrassLine, 1, 22);
        field.ContentMarginLeft = field.ContentMarginRight = 18;
        field.ContentMarginTop = field.ContentMarginBottom = 10;
        t.SetStylebox("normal", "LineEdit", field);
        t.SetStylebox("read_only", "LineEdit", field);
        t.SetStylebox("focus", "LineEdit", FocusRing(22));
        t.SetColor("font_color", "LineEdit", Text);
        t.SetColor("font_placeholder_color", "LineEdit", TextMuted);
        t.SetColor("caret_color", "LineEdit", Brass);
        t.SetFontSize("font_size", "LineEdit", 14);

        // A small number typed in a row (the deck builder's count of a card).
        var count = Box(ButtonSurface, BrassLine, 1, 10);
        count.ContentMarginLeft = count.ContentMarginRight = 6;
        count.ContentMarginTop = count.ContentMarginBottom = 4;
        t.SetTypeVariation(V.Count, "LineEdit");
        t.SetStylebox("normal", V.Count, count);
        t.SetStylebox("read_only", V.Count, count);
        t.SetStylebox("focus", V.Count, FocusRing(10));

        // Several lines (the deck list paste box, #185): the same field with square corners.
        var box = Box(ButtonSurface, BrassLine, 1, 14);
        box.ContentMarginLeft = box.ContentMarginRight = 14;
        box.ContentMarginTop = box.ContentMarginBottom = 10;
        t.SetStylebox("normal", "TextEdit", box);
        t.SetStylebox("read_only", "TextEdit", box);
        t.SetStylebox("focus", "TextEdit", FocusRing(14));
        t.SetColor("font_color", "TextEdit", Text);
        t.SetColor("font_placeholder_color", "TextEdit", TextMuted);
        t.SetColor("caret_color", "TextEdit", Brass);
        t.SetFontSize("font_size", "TextEdit", 14);

        t.SetStylebox("panel", "PopupMenu", Box(SurfaceStrong, BrassLineStrong, 1, 10));
        t.SetStylebox("hover", "PopupMenu", Box(ButtonSurfaceHover, Gold, 1, 6));
        t.SetColor("font_color", "PopupMenu", Text);
        t.SetColor("font_hover_color", "PopupMenu", Gold);
        t.SetFontSize("font_size", "PopupMenu", 14);
        t.SetConstant("v_separation", "PopupMenu", 10);

        t.SetStylebox("panel", "TooltipPanel", Box(SurfaceStrong, BrassLineStrong, 1, 8));
        t.SetColor("font_color", "TooltipLabel", Text);

        t.SetStylebox("panel", "ScrollContainer", new StyleBoxEmpty());
        // Mana chips are [bgcolor] runs: no highlight padding, or a chip covers the commas and
        // spaces beside it.
        t.SetConstant("text_highlight_h_padding", "RichTextLabel", 0);
        t.SetConstant("text_highlight_v_padding", "RichTextLabel", 1);
        t.SetStylebox("scroll", "VScrollBar", Box(new Color(0, 0, 0, 0.2f), new Color(0, 0, 0, 0), 0, 4));
        t.SetStylebox("grabber", "VScrollBar", Box(BrassLine, BrassLine, 0, 4));
        t.SetStylebox("grabber_highlight", "VScrollBar", Box(BrassLineStrong, BrassLineStrong, 0, 4));
        t.SetStylebox("grabber_pressed", "VScrollBar", Box(Brass, Brass, 0, 4));
        t.SetStylebox("scroll", "HScrollBar", Box(new Color(0, 0, 0, 0.2f), new Color(0, 0, 0, 0), 0, 4));
        t.SetStylebox("grabber", "HScrollBar", Box(BrassLine, BrassLine, 0, 4));
        t.SetStylebox("grabber_highlight", "HScrollBar", Box(BrassLineStrong, BrassLineStrong, 0, 4));
        t.SetStylebox("grabber_pressed", "HScrollBar", Box(Brass, Brass, 0, 4));

        foreach (var toggle in new[] { "CheckButton", "CheckBox" })
        {
            foreach (var colour in new[] { "font_color", "font_hover_color", "font_pressed_color", "font_hover_pressed_color", "font_focus_color" })
                t.SetColor(colour, toggle, Text);
            t.SetFontSize("font_size", toggle, 15);
            t.SetStylebox("focus", toggle, FocusRing(8));
            foreach (var s in new[] { "normal", "hover", "pressed", "hover_pressed" })
                t.SetStylebox(s, toggle, new StyleBoxEmpty());
        }
        BuildPreviewTheme(t);
        return t;
    }

    // #77: the same theme with MSDF fonts (same bytes, same variation settings). Built once.
    private static void BuildPreviewTheme(GTheme root)
    {
        var copies = new Dictionary<Font, Font>();
        Font Msdf(Font font)
        {
            if (copies.TryGetValue(font, out var known)) return known;
            Font copy = font switch
            {
                FontFile file => new FontFile { Data = file.Data, MultichannelSignedDistanceField = true, GenerateMipmaps = false },
                FontVariation variation => Varied(variation),
                _ => font,
            };
            copies[font] = copy;
            return copy;
        }
        FontVariation Varied(FontVariation v)
        {
            var copy = (FontVariation)v.Duplicate();
            if (v.BaseFont != null) copy.BaseFont = Msdf(v.BaseFont);
            return copy;
        }
        var p = new GTheme();
        p.MergeWith(root);
        p.DefaultFontSize = root.DefaultFontSize;
        if (root.DefaultFont != null) p.DefaultFont = Msdf(root.DefaultFont);
        foreach (var type in root.GetFontTypeList())
        foreach (var name in root.GetFontList(type))
            if (root.GetFont(name, type) is { } font) p.SetFont(name, type, Msdf(font));
        PreviewTheme = p;
        PreviewPipFont = PipFont == null ? null : Msdf(PipFont);
    }

    /// <summary>The 3 px outside ring and soft glow that marks a card.</summary>
    public static StyleBoxFlat Glow(Color ring, Color glow, float cardWidth, int ringWidth = RingWidth, int glowSize = GlowSize)
    {
        var radius = (int)Mathf.Round(cardWidth * CardCornerFraction) + ringWidth;
        var box = Box(new Color(0, 0, 0, 0), ring, ringWidth, radius, glow, glowSize);
        box.DrawCenter = false;
        box.SetExpandMarginAll(ringWidth);
        return box;
    }

    public static StyleBoxFlat Box(Color bg, Color border, int borderWidth, int radius, Color? shadow = null, int shadowSize = 0)
    {
        var b = new StyleBoxFlat { BgColor = bg, BorderColor = border, AntiAliasing = true };
        b.SetBorderWidthAll(borderWidth);
        b.SetCornerRadiusAll(radius);
        if (shadow is { } s && shadowSize > 0)
        {
            b.ShadowColor = s;
            b.ShadowSize = shadowSize;
        }
        return b;
    }

    /// <summary>The keyboard focus ring (pale, never a gameplay colour).</summary>
    public static StyleBoxFlat FocusRing(int radius, int width = 2, Color? colour = null)
    {
        var f = Box(new Color(0, 0, 0, 0), colour ?? Focus, width, radius + 3);
        f.DrawCenter = false;
        f.SetExpandMarginAll(3);
        return f;
    }

    private static void Label(GTheme t, string name, Color colour, int size, Font? font)
    {
        t.SetTypeVariation(name, "Label");
        t.SetColor("font_color", name, colour);
        t.SetFontSize("font_size", name, size);
        if (font != null) t.SetFont("font", name, font);
    }

    private static void Panel(GTheme t, string name, StyleBoxFlat box, int marginV, int? marginH = null)
    {
        box.ContentMarginTop = box.ContentMarginBottom = marginV;
        box.ContentMarginLeft = box.ContentMarginRight = marginH ?? marginV;
        t.SetTypeVariation(name, "PanelContainer");
        t.SetStylebox("panel", name, box);
    }

    /// <summary>One button variant on the component (#28): its look in every state, the focus ring
    /// of the same shape, and content margins that keep the hit area at least
    /// <see cref="Tokens.ButtonHitMin"/> tall and centre the label on its cap height.</summary>
    private static void Skin(GTheme t, string type, Majik.Client.Ui.Paint.ButtonLook look, Color fg, int size, int padH, Font? font,
        float capHeight, int padV = 0, bool lit = false, bool toggle = false)
    {
        if (type != "Button") t.SetTypeVariation(type, "Button");
        ButtonBox Box(Majik.Client.Ui.Paint.ButtonState s, bool focus = false)
        {
            // The label centres on this state's face: a pressed face drops and its lip collapses.
            var g = Majik.Client.Ui.Paint.ButtonSkin.Geometry(look, s, 200, ButtonHitMin + look.LipHeight, 1);
            var (top, bottom) = LabelMargins(font, size, capHeight, padV, g.LipHeight - (g.Face.Y - g.Outer.Y));
            var b = new ButtonBox(look, s, type, focus);
            b.ContentMarginLeft = b.ContentMarginRight = padH;
            b.ContentMarginTop = top;
            b.ContentMarginBottom = bottom;
            return b;
        }
        t.SetStylebox("normal", type, Box(Majik.Client.Ui.Paint.ButtonState.Rest));
        t.SetStylebox("hover", type, Box(Majik.Client.Ui.Paint.ButtonState.Hover));
        // A toggle that is on draws "pressed" (Godot's name for on): the On look. Anything else presses.
        var pressed = Box(toggle ? Majik.Client.Ui.Paint.ButtonState.On : Majik.Client.Ui.Paint.ButtonState.Pressed);
        t.SetStylebox("pressed", type, pressed);
        t.SetStylebox("hover_pressed", type, pressed);
        t.SetStylebox("disabled", type, Box(Majik.Client.Ui.Paint.ButtonState.Disabled));
        t.SetStylebox("focus", type, Box(Majik.Client.Ui.Paint.ButtonState.Rest, focus: true));
        t.SetColor("font_color", type, fg);
        t.SetColor("font_hover_color", type, lit ? fg : Text);
        t.SetColor("font_pressed_color", type, lit ? fg : Gold);
        t.SetColor("font_hover_pressed_color", type, lit ? fg : Gold);
        t.SetColor("font_focus_color", type, lit ? fg : Text);
        t.SetColor("font_disabled_color", type, TextMuted);
        t.SetFontSize("font_size", type, size);
        if (font != null) t.SetFont("font", type, font);
    }

    /// <summary>Top and bottom content margins: at least the hit area, the label's cap height on the
    /// face's centre (<paramref name="lip"/>: how far the face's centre is above the button's, times
    /// two), never under <paramref name="padV"/>.</summary>
    public static (int Top, int Bottom) LabelMargins(Font? font, int size, float capHeight, int padV, float lip)
    {
        var ascent = font?.GetAscent(size) ?? size * 0.95f;
        var descent = font?.GetDescent(size) ?? size * 0.25f;
        var line = ascent + descent;
        var total = Math.Max(padV * 2, ButtonHitMin - line);
        // Godot centres the line box (shifted up by `shift` here); the caps' centre is
        // (ascent - descent - cap) / 2 below the line box's centre, and the face's centre is lip / 2
        // above the button's.
        var shift = (ascent - descent - capHeight * size) / 2 + lip / 2;
        var top = Mathf.RoundToInt(total / 2 - shift);
        return (Math.Max(0, top), Math.Max(0, Mathf.RoundToInt(total) - Math.Max(0, top)));
    }
    private static Font? LoadFont(string file)
    {
        var path = $"res://assets/fonts/{file}";
        if (!FileAccess.FileExists(path)) return null;
        var bytes = FileAccess.GetFileAsBytes(path);
        if (bytes.Length == 0) return null;
        // Mipmaps: card text is drawn at the canonical size and scaled down with the card; without
        // them thin strokes (Marcellus arms, the bar of a small "R") drop out.
        return new FontFile { Data = bytes, GenerateMipmaps = true };
    }
}
