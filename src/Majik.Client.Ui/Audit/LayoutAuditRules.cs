using Majik.Client.Presentation.Match;
using Majik.Client.Presentation.Prompts;
using Majik.Client.Ui.Board;
using Majik.Client.Ui.Layout;

namespace Majik.Client.Ui.Audit;

public enum Severity { Hard, Warning }

/// <summary>One thing the layout audit found on one frame.</summary>
public sealed record AuditFinding(string Scene, string Rule, Severity Severity, string NodePath, Box Rect, string Detail);

/// <summary>What a node on screen is, for the audit.</summary>
public enum AuditRole { Button, Card, Text, Other }

/// <summary>
/// One visible node of a settled frame, as the Godot side measured it (rects in logical pixels
/// of the viewport; <see cref="FontPx"/> in physical pixels). The Godot collector only measures;
/// every judgement is in <see cref="LayoutAuditRules"/>.
/// </summary>
public sealed record AuditNode(string Path, AuditRole Role, Box Rect)
{
    /// <summary>A control the player can click or focus (button, card).</summary>
    public bool Interactive { get; init; }

    public bool Disabled { get; init; }

    /// <summary>Under the modal layer (a prompt dialog, the zone fan).</summary>
    public bool InModal { get; init; }

    /// <summary>Inside a card (printed text on a card miniature).</summary>
    public bool OnCard { get; init; }

    /// <summary>Inside a scroll container (overflow scrolls by design).</summary>
    public bool InScroll { get; init; }

    // ── Text ──
    public string? Text { get; init; }
    public float FontPx { get; init; }
    public float FontLogicalPx { get; init; }
    public Rgba? Foreground { get; init; }
    public Rgba? Background { get; init; }

    /// <summary>The text does not fit its rect (trimmed, ellipsised or lines hidden).</summary>
    public bool Overflows { get; init; }

    /// <summary>On-screen rotation in degrees of the transform this is drawn under (0 = upright).</summary>
    public float Angle { get; init; }

    /// <summary>A 1 px line or border (a hairline, a divider): it stair-steps when drawn at an angle.</summary>
    public bool ThinLine { get; init; }

    // ── Cards ──
    public BoardZone? Zone { get; init; }
    public Guid? Key { get; init; }
    public CardGlow Glow { get; init; }

    /// <summary>The colour actually applied to the glow, by token name ("gold", "cyan", "ember", "green", "").</summary>
    public string GlowColour { get; init; } = "";
    public bool Dim { get; init; }
    public bool Clickable { get; init; }
    public bool Moving { get; init; }

    // ── Painted buttons (#28), on a node with Area = ButtonSkinArea whose Rect is the hit area ──
    /// <summary>The drawn shape (the outline's outer edge).</summary>
    public Box? ButtonShape { get; init; }
    public float RingWidth { get; init; }

    /// <summary>The visible face: the shape less the lip below it (and less the step down when pressed).</summary>
    public Box? ButtonFace { get; init; }

    /// <summary>How far the ring's outer edge is from the shape's edge (device px, <c>OutlineCheck</c>).</summary>
    public float OutlineError { get; init; }

    /// <summary>The label's capital letters: its text width by its cap height, where it is drawn.</summary>
    public Box? LabelCaps { get; init; }

    /// <summary>The node is not where its layout put it (position differs from its target).</summary>
    public bool OffTarget { get; init; }

    /// <summary>The board region the node belongs in, when it has one.</summary>
    public Box? Region { get; init; }

    /// <summary>A land pile or attached group (cards in it may overlap).</summary>
    public string? Group { get; init; }

    /// <summary>A hand card raised and enlarged because the pointer or keyboard focus is on it.</summary>
    public bool Raised { get; init; }

    /// <summary>This node is a screen column ("stack", "log"): columns never intersect.</summary>
    public string? Column { get; init; }

    /// <summary>A banner that belongs to a column (the "Fizzled" caption in "stack"): it stays inside it.</summary>
    public string? BannerIn { get; init; }

    /// <summary>What part of the screen this node is or belongs to: "preview", "hidden-hand" (the
    /// shown player's card backs and their count), "log", "hand-tab", "name-bar" (a card's printed name, as displayed).</summary>
    public string? Area { get; init; }

    /// <summary>Drawn over the board (the floating preview, #77): board cards and arrows run under it by design.</summary>
    public bool Overlay { get; init; }

    /// <summary>A drawn line or arrow, from (X1, Y1) to (X2, Y2).</summary>
    public (float X1, float Y1, float X2, float Y2)? Segment { get; init; }

    /// <summary>An arrow (#148): its curve from start to tip, and the corners of its head (also drawn).</summary>
    public IReadOnlyList<(float X, float Y)>? ArrowPath { get; init; }
    public IReadOnlyList<(float X, float Y)>? ArrowHead { get; init; }

    /// <summary>The stack entry the arrow starts on, and what it points at (null: not a stack-to-target arrow).</summary>
    public Box? ArrowSource { get; init; }
    public Box? ArrowTarget { get; init; }
}

/// <summary>The prompt side of a frame: what the screen must let the player answer.</summary>
public sealed record AuditPrompt(
    bool Pending,
    string Kind,
    bool PrimaryVisible,
    string PrimaryLabel,
    int AnswerControls,
    bool ModalOpen,
    bool ModalHasFocus);

public sealed record AuditFrame(string Scene, Box Viewport, IReadOnlyList<AuditNode> Nodes, AuditPrompt? Prompt,
    IReadOnlyDictionary<Guid, IReadOnlySet<CardGlow>>? AllowedGlows = null);

/// <summary>
/// The layout audit (layer 1 of the visual check): deterministic rules over a settled frame. Every
/// rule is a hard failure; the exceptions are listed next to the rule with their reason.
/// </summary>
public static class LayoutAuditRules
{
    public const string OnScreen = "on-screen";
    public const string NotClipped = "not-clipped";
    public const string NoOverlap = "no-overlap";
    public const string FontFloor = "legible-size";
    public const string TextContrast = "legible-contrast";
    public const string Answerable = "answerable";
    public const string Highlights = "highlights-match";
    public const string GlowColour = "glow-colour";
    public const string DimClickable = "dim-not-clickable";
    public const string Orphaned = "nothing-orphaned";
    public const string NoDefectText = "no-defect-text";
    public const string ColumnsApart = "columns-apart";
    public const string ArrowsClear = "arrows-clear-preview";
    public const string ArrowOnTarget = "arrow-on-target";
    public const string ArrowClipped = "arrow-clipped";
    public const string PreviewClear = "preview-clear";
    public const string HiddenHandClear = "hidden-hand-clear";
    public const string NoTruncatedTab = "no-truncated-hand-tab";
    public const string NoCutCardName = "no-cut-card-name";
    public const string NoRotatedText = "no-rotated-text";

    /// <summary>An angle within this of a multiple of 90 degrees draws pixel-aligned.</summary>
    public const float AxisToleranceDegrees = 0.5f;
    public const string Ellipsis = "ellipsis";
    public const string TextApart = "text-apart";
    public const string KeycapClear = "keycap-clear";
    public const string BadgeClear = "badge-clear";
    public const string BadgeApart = "badge-apart";

    /// <summary><see cref="AuditNode.Area"/> of a board card's badge (plaque, pile count, counters,
    /// tag, tap mark) and of a board card's name bar (its box, upright cards only) (#38).</summary>
    public const string BoardBadgeArea = "board-badge", NameBarBoxArea = "name-bar-box";
    public const string OutlineFlush = "outline-flush";
    public const string ButtonTextClear = "button-text-clear";
    public const string LabelCentred = "label-centred";
    public const string ButtonHit = "button-hit";

    /// <summary><see cref="AuditNode.Area"/> of a painted button (#28).</summary>
    public const string ButtonSkinArea = "button-skin";

    /// <summary><see cref="AuditNode.Area"/> of a drawn keycap, of a button's label (its text
    /// extent), of a card's P/T plaque and of a card's rules text box.</summary>
    public const string KeycapArea = "keycap", ButtonLabelArea = "button-label", PlaqueArea = "pt-plaque", RulesArea = "rules-text";

    /// <summary><see cref="AuditNode.Area"/> of the floating preview as a whole (the card and the
    /// note under it), of the card it previews (the hovered card) and of the action cluster (the
    /// prompt's words, the phase stops and the buttons) (#77).</summary>
    public const string PreviewOverlayArea = "preview-overlay", PreviewAnchorArea = "preview-anchor", ActionClusterArea = "action-cluster";

    /// <summary><see cref="AuditNode.Area"/> of a modal's own floating preview (#149), the card it previews
    /// and each of the modal's buttons: the preview stays on the window and never covers the card or a button.</summary>
    public const string ModalPreviewOverlayArea = "modal-preview-overlay", ModalPreviewAnchorArea = "modal-preview-anchor", ModalButtonArea = "modal-button", ModalHeadingArea = "modal-heading";

    public static readonly string[] All =
        [OnScreen, NotClipped, NoOverlap, FontFloor, TextContrast, Answerable, Highlights, GlowColour, DimClickable, Orphaned, NoDefectText, ColumnsApart, ArrowsClear, ArrowOnTarget, ArrowClipped, PreviewClear, HiddenHandClear, NoTruncatedTab, NoCutCardName, NoRotatedText, Ellipsis, TextApart, KeycapClear, BadgeClear, BadgeApart, OutlineFlush, ButtonTextClear, LabelCentred, ButtonHit];

    /// <summary>The one gallery scene that exists to show an unanswerable prompt (and its defect line).</summary>
    public const string DefectScene = "unknown-prompt";

    /// <summary>Smallest text, in physical pixels: <c>Tokens.FontBodyMin</c> (13) at the smallest UI
    /// scale (<c>Tokens.MinUiScale</c> 0.9) is 11.7; half a pixel of rounding is allowed.</summary>
    public const float FontFloorPx = 11.2f;

    /// <summary>Overlaps and edges closer than this (rounding, glow-less borders) are not findings.</summary>
    public const float Tolerance = 1.5f;

    /// <summary>The least of a revealed card in the shown player's hand that must show below the top edge.</summary>
    public const float MinShownHandPeek = 40;

    public static IReadOnlyList<AuditFinding> Check(AuditFrame frame)
    {
        ArgumentNullException.ThrowIfNull(frame);
        var findings = new List<AuditFinding>();
        CheckOnScreen(frame, findings);
        CheckClipped(frame, findings);
        CheckOverlap(frame, findings);
        CheckLegible(frame, findings);
        CheckAnswerable(frame, findings);
        CheckHighlights(frame, findings);
        CheckOrphans(frame, findings);
        CheckDefectText(frame, findings);
        CheckColumns(frame, findings);
        CheckRealGame(frame, findings);
        CheckArrows(frame, findings);
        CheckTextApart(frame, findings);
        CheckKeycapsAndPlaques(frame, findings);
        CheckBoardBadges(frame, findings);
        CheckButtons(frame, findings);
        return findings;
    }

    private static AuditFinding Hard(AuditFrame f, string rule, AuditNode n, string detail) =>
        new(f.Scene, rule, Severity.Hard, n.Path, n.Rect, detail);

    // ── Arrows (#148) ─────────────────────────────────────────────────────
    // A stack-to-target arrow starts on its stack entry and ends on its target (a card on either
    // battlefield, a player's life sphere, a stack entry, a pile, a revealed card); any arrow stays
    // wholly inside the window: head and curve are never cut off by its edge.
    private static void CheckArrows(AuditFrame f, List<AuditFinding> o)
    {
        const float slack = 1.5f;
        foreach (var arrow in f.Nodes.Where(n => n.ArrowPath is { Count: > 0 }))
        {
            var path = arrow.ArrowPath!;
            var off = path.Concat(arrow.ArrowHead ?? []).Cast<(float X, float Y)?>().FirstOrDefault(p => p!.Value.X < f.Viewport.X - 0.01f || p.Value.X > f.Viewport.Right + 0.01f
                || p.Value.Y < f.Viewport.Y - 0.01f || p.Value.Y > f.Viewport.Bottom + 0.01f);
            if (off is { } outside)
                o.Add(Hard(f, ArrowClipped, arrow, $"an arrow runs off the window at ({outside.X:0}, {outside.Y:0})"));
            if (arrow.ArrowTarget is { } target && !Inside(target, path[^1], slack))
                o.Add(Hard(f, ArrowOnTarget, arrow, $"an arrow ends at ({path[^1].X:0}, {path[^1].Y:0}), off its target"));
            if (arrow.ArrowSource is { } source && !Inside(source, path[0], slack))
                o.Add(Hard(f, ArrowOnTarget, arrow, $"an arrow starts at ({path[0].X:0}, {path[0].Y:0}), off its stack entry"));
        }
    }

    private static bool Inside(Box b, (float X, float Y) p, float slack) =>
        p.X >= b.X - slack && p.X <= b.Right + slack && p.Y >= b.Y - slack && p.Y <= b.Bottom + slack;

    // ── Rules a real game broke while the scripted scenes passed ────────
    // No arrow or line crosses the preview panel (one drawn over the board, #77, has the arrows
    // under it); the floating preview never covers the action cluster, the log column or the card
    // it previews; no battlefield card runs under the shown player's card backs or their count; a hand
    // tab never shows a cut name. Any other text cut with "…" (outside the log, which may wrap) is
    // a warning listed in the report.
    private static void CheckRealGame(AuditFrame f, List<AuditFinding> o)
    {
        foreach (var preview in f.Nodes.Where(n => n.Area == "preview" && !n.Overlay))
        foreach (var arrow in f.Nodes.Where(n => n.Segment != null))
            if (SegmentHits(arrow.Segment!.Value, preview.Rect))
                o.Add(Hard(f, ArrowsClear, arrow, "an arrow or line crosses the preview panel"));
        foreach (var overlay in f.Nodes.Where(n => n.Area == PreviewOverlayArea))
        foreach (var kept in f.Nodes.Where(n => n.Area is ActionClusterArea or PreviewAnchorArea || n.Column == "log"))
            if (OverlapArea(overlay.Rect, kept.Rect, Tolerance) > 0)
                o.Add(Hard(f, PreviewClear, overlay, $"the floating preview covers {(kept.Area == PreviewAnchorArea ? "the card it previews" : kept.Column == "log" ? "the log column" : "the action cluster")}"));
        // #149: a card-picking modal's preview is on the window and clear of the card it previews and the modal's buttons.
        foreach (var overlay in f.Nodes.Where(n => n.Area == ModalPreviewOverlayArea))
        {
            var r = overlay.Rect;
            if (r.X < f.Viewport.X - Tolerance || r.Y < f.Viewport.Y - Tolerance || r.Right > f.Viewport.Right + Tolerance || r.Bottom > f.Viewport.Bottom + Tolerance)
                o.Add(Hard(f, PreviewClear, overlay, "the modal's floating preview runs off the window"));
            foreach (var kept in f.Nodes.Where(n => n.Area is ModalPreviewAnchorArea or ModalButtonArea or ModalHeadingArea))
                if (OverlapArea(overlay.Rect, kept.Rect, Tolerance) > 0)
                    o.Add(Hard(f, PreviewClear, overlay, $"the modal's floating preview covers {(kept.Area == ModalPreviewAnchorArea ? "the card it previews" : kept.Area == ModalHeadingArea ? "the modal's heading or instruction" : "one of the modal's buttons")}"));
        }
        foreach (var backs in f.Nodes.Where(n => n.Area == "hidden-hand"))
        foreach (var card in f.Nodes.Where(n => n.Role == AuditRole.Card && n.Zone == BoardZone.Battlefield))
            if (OverlapArea(card.Rect, backs.Rect, Tolerance) > 0)
                o.Add(Hard(f, HiddenHandClear, card, "a battlefield card runs under the shown player's hidden hand"));
        // Text and hairlines are drawn upright (a card face is baked into a texture, then the
        // texture turns): a live Control at an angle rasterises glyphs and 1 px lines unevenly.
        foreach (var n in f.Nodes.Where(n => (!string.IsNullOrWhiteSpace(n.Text) || n.ThinLine) && OffAxis(n.Angle)))
            o.Add(Hard(f, NoRotatedText, n, $"{(n.ThinLine ? "a 1 px line" : $"text \"{Short(n.Text)}\"")} is drawn at {n.Angle:0.#} degrees"));
        foreach (var n in f.Nodes.Where(n => n.Text is { } t && t.TrimEnd().EndsWith('…')
            && !EllipsisCopy.Any(c => t.TrimEnd().EndsWith(c, StringComparison.Ordinal))))
        {
            if (n.Area == "hand-tab") o.Add(Hard(f, NoTruncatedTab, n, $"a hand tab shows a cut name: \"{Short(n.Text)}\""));
            else if (n.Area == "name-bar") o.Add(Hard(f, NoCutCardName, n, $"a card's name bar shows a cut name: \"{Short(n.Text)}\""));
            else if (n.Area != "log") o.Add(new(f.Scene, Ellipsis, Severity.Warning, n.Path, n.Rect, $"text cut with an ellipsis: \"{Short(n.Text)}\""));
        }
    }

    private static bool OffAxis(float degrees)
    {
        var m = Math.Abs(degrees % 90f);
        return Math.Min(m, 90f - m) > AxisToleranceDegrees;
    }

    // ── Text apart ───────────────────────────────────────────────────────
    // Two pieces of text never run into each other (a stack caption into the prompt's heading).
    // Not checked: text printed on cards, under a modal, or in a scroll container.
    private static void CheckTextApart(AuditFrame f, List<AuditFinding> o)
    {
        var texts = f.Nodes.Where(n => n.Role == AuditRole.Text && !n.OnCard && !n.InModal && !n.InScroll
            && n.Area == null && !string.IsNullOrWhiteSpace(n.Text)).ToList();
        for (var i = 0; i < texts.Count; i++)
        for (var j = i + 1; j < texts.Count; j++)
        {
            var (a, b) = (texts[i], texts[j]);
            if (IsAncestor(a.Path, b.Path) || IsAncestor(b.Path, a.Path)) continue;
            if (OverlapArea(a.Rect, b.Rect, Tolerance) > 0)
                o.Add(Hard(f, TextApart, a, $"\"{Short(a.Text)}\" runs into \"{Short(b.Text)}\""));
        }
    }

    // ── Painted buttons (#28) ───────────────────────────────────────────
    // The ring's outer edge is the shape's edge (OutlineCheck, within half a device pixel); the
    // label's caps keep ButtonSkin.TextClearance inside the ring and sit on the face's centre (the
    // face is the shape above the lip) within LabelCentreTolerance; a button that can be clicked
    // or focused is at least ButtonSkin.HitMin tall and its hit area is no more than
    // ButtonSkin.HitSlop past the shape on any side.
    public const float LabelCentreTolerance = 1.5f;

    private static void CheckButtons(AuditFrame f, List<AuditFinding> o)
    {
        foreach (var b in f.Nodes.Where(n => n.Area == ButtonSkinArea && n.ButtonShape != null))
        {
            var s = b.ButtonShape!.Value;
            if (b.OutlineError > Paint.OutlineCheck.Tolerance)
                o.Add(Hard(f, OutlineFlush, b, $"the ring of \"{Short(b.Text)}\" is {b.OutlineError:0.##} px off the button's edge"));
            if (b.LabelCaps is { } caps)
            {
                var face = b.ButtonFace ?? s;
                var inset = b.RingWidth + Paint.ButtonSkin.TextClearance;
                var room = Math.Min(Math.Min(caps.X - s.X, s.X + s.Width - (caps.X + caps.Width)), Math.Min(caps.Y - s.Y, face.Bottom - (caps.Y + caps.Height)));
                if (room < inset - 0.5f)
                    o.Add(Hard(f, ButtonTextClear, b, $"the label \"{Short(b.Text)}\" is {room:0.#} px from the edge (at least {inset:0.#})"));
                var centre = face.Y + face.Height / 2;
                var mid = caps.Y + caps.Height / 2;
                if (Math.Abs(mid - centre) > LabelCentreTolerance)
                    o.Add(Hard(f, LabelCentred, b, $"the label \"{Short(b.Text)}\" sits {mid - centre:+0.#;-0.#} px off the face's centre"));
            }
            if (b.Clickable)
            {
                var r = b.Rect;
                var slop = Math.Max(Math.Max(s.X - r.X, r.X + r.Width - (s.X + s.Width)), Math.Max(s.Y - r.Y, r.Y + r.Height - (s.Y + s.Height)));
                if (r.Height < Paint.ButtonSkin.HitMin - 0.5f)
                    o.Add(Hard(f, ButtonHit, b, $"\"{Short(b.Text)}\" can be hit only {r.Height:0.#} px tall (at least {Paint.ButtonSkin.HitMin})"));
                else if (slop > Paint.ButtonSkin.HitSlop + 0.5f)
                    o.Add(Hard(f, ButtonHit, b, $"\"{Short(b.Text)}\" can be hit {slop:0.#} px past its shape (at most {Paint.ButtonSkin.HitSlop})"));
            }
        }
    }

    // ── Board badges (#38) ──────────────────────────────────────────────
    // A board card's badge never covers another card's badge or name bar; cards of one pile or of
    // one evenly overlapping row (one Group) overlap by design.
    private static void CheckBoardBadges(AuditFrame f, List<AuditFinding> o)
    {
        var badges = f.Nodes.Where(n => n.Area == BoardBadgeArea).ToList();
        var bars = f.Nodes.Where(n => n.Area == NameBarBoxArea).ToList();
        bool Apart(AuditNode a, AuditNode b) => a.Key == b.Key || (a.Group != null && a.Group == b.Group);
        for (var i = 0; i < badges.Count; i++)
        {
            var a = badges[i];
            for (var j = i + 1; j < badges.Count; j++)
                if (!Apart(a, badges[j]) && OverlapArea(a.Rect, badges[j].Rect, Tolerance) > 0)
                    o.Add(Hard(f, BadgeApart, a, $"a badge covers another card's badge ({badges[j].Path})"));
            foreach (var bar in bars)
                if (!Apart(a, bar) && OverlapArea(a.Rect, bar.Rect, Tolerance) > 0)
                    o.Add(Hard(f, BadgeApart, a, $"a badge covers another card's name ({bar.Path})"));
        }
    }

    // ── Keycaps and plaques (#23, #26) ──────────────────────────────────
    // A button's label never runs into its keycap. A P/T plaque is never over its own card's rules
    // text, and in a modal no other card is drawn over it (the next tile in a row).
    private static void CheckKeycapsAndPlaques(AuditFrame f, List<AuditFinding> o)
    {
        foreach (var cap in f.Nodes.Where(n => n.Area == KeycapArea))
        foreach (var label in f.Nodes.Where(n => n.Area == ButtonLabelArea))
            if (OverlapArea(cap.Rect, label.Rect, Tolerance) > 0)
                o.Add(Hard(f, KeycapClear, label, $"the label \"{Short(label.Text)}\" runs into its \"{cap.Text}\" keycap"));
        foreach (var plaque in f.Nodes.Where(n => n.Area == PlaqueArea))
        {
            foreach (var rules in f.Nodes.Where(n => n.Area == RulesArea && n.Key == plaque.Key))
                if (OverlapArea(plaque.Rect, rules.Rect, Tolerance) > 0)
                    o.Add(Hard(f, BadgeClear, plaque, "the P/T plaque covers its card's rules text"));
            if (!plaque.InModal) continue;
            foreach (var card in f.Nodes.Where(n => n.Role == AuditRole.Card && n.InModal && !IsAncestor(n.Path, plaque.Path)))
                if (OverlapArea(plaque.Rect, card.Rect, Tolerance) > 0)
                    o.Add(Hard(f, BadgeClear, plaque, "another card in the modal covers this P/T plaque"));
        }
    }

    /// <summary>Copy that ends with an ellipsis on purpose (a wait in progress), not a cut.</summary>
    public static readonly string[] EllipsisCopy = ["is deciding…", "Working…", "Casting…"];

    /// <summary>The segment passes through the box (Liang–Barsky clip).</summary>
    public static bool SegmentHits((float X1, float Y1, float X2, float Y2) s, Box b)
    {
        float t0 = 0, t1 = 1, dx = s.X2 - s.X1, dy = s.Y2 - s.Y1;
        foreach (var (p, q) in new[] { (-dx, s.X1 - b.X), (dx, b.Right - s.X1), (-dy, s.Y1 - b.Y), (dy, b.Bottom - s.Y1) })
        {
            if (p == 0) { if (q < 0) return false; continue; }
            var r = q / p;
            if (p < 0) { if (r > t1) return false; if (r > t0) t0 = r; }
            else { if (r < t0) return false; if (r < t1) t1 = r; }
        }
        return t0 < t1;
    }

    // ── No defect text ───────────────────────────────────────────────────
    // An engine-defect line or an UnknownPrompt name on screen means a broken state (a prompt the
    // client cannot read, or one scene leaking into the next). Exception: the scene made to show it.
    private static void CheckDefectText(AuditFrame f, List<AuditFinding> o)
    {
        if (f.Scene.Contains(DefectScene, StringComparison.OrdinalIgnoreCase)) return;
        foreach (var n in f.Nodes.Where(n => n.Text is { } t
            && (t.Contains("defect", StringComparison.OrdinalIgnoreCase) || t.Contains("UnknownPrompt", StringComparison.Ordinal))))
            o.Add(Hard(f, NoDefectText, n, $"defect text on screen: \"{Short(n.Text)}\""));
    }

    // ── Columns apart ────────────────────────────────────────────────────
    // The stack column and the log column never intersect; no stack card reaches into the log;
    // a column's banner stays inside its column.
    private static void CheckColumns(AuditFrame f, List<AuditFinding> o)
    {
        var columns = f.Nodes.Where(n => n.Column != null).ToList();
        for (var i = 0; i < columns.Count; i++)
        for (var j = i + 1; j < columns.Count; j++)
            if (OverlapArea(columns[i].Rect, columns[j].Rect, Tolerance) > 0)
                o.Add(Hard(f, ColumnsApart, columns[i], $"the {columns[i].Column} column intersects the {columns[j].Column} column"));
        foreach (var log in columns.Where(c => c.Column == "log"))
        foreach (var card in f.Nodes.Where(n => n.Zone == BoardZone.Stack && !n.InModal))
            if (OverlapArea(card.Rect, log.Rect, Tolerance) > 0)
                o.Add(Hard(f, ColumnsApart, card, "a stack card reaches into the log column"));
        foreach (var banner in f.Nodes.Where(n => n.BannerIn != null))
        {
            var home = columns.FirstOrDefault(c => c.Column == banner.BannerIn);
            var r = banner.Rect;
            if (home is { } h && (r.X < h.Rect.X - Tolerance || r.Right > h.Rect.Right + Tolerance || r.Y < h.Rect.Y - Tolerance || r.Bottom > h.Rect.Bottom + Tolerance))
                o.Add(Hard(f, ColumnsApart, banner, $"the banner \"{Short(banner.Text)}\" leaves the {banner.BannerIn} column"));
        }
    }

    // ── On screen ─────────────────────────────────────────────────────────
    // Exception: a hand card sits partly below the window edge by design; it must keep
    // HandFanLayout.MinRestVisible of its height in view (and all of its width). A control inside
    // a scroll container is reached by scrolling (the deck list), so only the container counts.
    private static void CheckOnScreen(AuditFrame f, List<AuditFinding> o)
    {
        var v = f.Viewport;
        foreach (var n in f.Nodes.Where(n => n.Interactive && !n.InScroll))
        {
            var r = n.Rect;
            var inX = r.X >= v.X - Tolerance && r.Right <= v.Right + Tolerance;
            if (n.Role == AuditRole.Card && n.Zone == BoardZone.Hand)
            {
                var visible = VisibleFraction(r, v);
                if (!inX || r.Y < v.Y - Tolerance || visible < HandFanLayout.MinRestVisible - 0.01f)
                    o.Add(Hard(f, OnScreen, n, $"hand card shows {visible:P0} of its height (at least {HandFanLayout.MinRestVisible:P0}) or leaves the sides"));
                continue;
            }
            // A revealed card in the shown player's hand (#33) peeks over the top edge like the backs
            // beside it: its bottom part (HiddenHandLayout's visible height) must show, no more.
            if (n.Role == AuditRole.Card && n.Zone == BoardZone.ShownHand)
            {
                if (!inX || r.Bottom < v.Y + MinShownHandPeek || r.Bottom > v.Bottom + Tolerance)
                    o.Add(Hard(f, OnScreen, n, $"a revealed card in the shown player's hand shows less than {MinShownHandPeek} px or leaves the sides"));
                continue;
            }
            if (!inX || r.Y < v.Y - Tolerance || r.Bottom > v.Bottom + Tolerance)
                o.Add(Hard(f, OnScreen, n, $"{Describe(n)} is not fully inside the {v.Width}x{v.Height} viewport"));
        }
    }

    /// <summary>Fraction of the rect's height inside the viewport.</summary>
    public static float VisibleFraction(Box r, Box viewport)
    {
        if (r.Height <= 0) return 0;
        var top = Math.Max(r.Y, viewport.Y);
        var bottom = Math.Min(r.Bottom, viewport.Bottom);
        return Math.Clamp((bottom - top) / r.Height, 0, 1);
    }

    // ── Not clipped ──────────────────────────────────────────────────────
    // Exceptions: printed text on a card miniature (it is cut by design; the preview shows the
    // card in full), and text inside a scroll container (it scrolls).
    private static void CheckClipped(AuditFrame f, List<AuditFinding> o)
    {
        foreach (var n in f.Nodes.Where(n => n.Role == AuditRole.Text && n.Overflows && !n.OnCard && !n.InScroll))
            o.Add(Hard(f, NotClipped, n, $"text does not fit: \"{Short(n.Text)}\""));
    }

    // ── No unintended overlap ────────────────────────────────────────────
    /// <summary>Overlaps the design allows, each with its reason. Anything else is a finding.</summary>
    public static readonly IReadOnlyList<(string Reason, Func<AuditNode, AuditNode, bool> Allows)> AllowedOverlaps =
    [
        ("hand fan neighbours overlap by design (HandFanLayout)", (a, b) => a.Zone == BoardZone.Hand && b.Zone == BoardZone.Hand),
        ("revealed cards in the shown player's hand overlap like the backs beside them (HiddenHandLayout, #33)", (a, b) => a.Zone == BoardZone.ShownHand && b.Zone == BoardZone.ShownHand),
        ("stack column entries cascade by design (StackLayout)", (a, b) => a.Zone == BoardZone.Stack && b.Zone == BoardZone.Stack),
        ("a modal sits over the dimmed board", (a, b) => a.InModal != b.InModal),
        ("the hovered or focused hand card is raised and enlarged over the board on purpose (a transient preview that follows the pointer)",
            (a, b) => a.Raised || b.Raised),
        ("cards of one land pile overlap by design (LandGroups), and so do the cards of a row too long even at the minimum scale (RowLayout.Overlapping)",
            (a, b) => a.Group != null && a.Group == b.Group),
    ];

    private static void CheckOverlap(AuditFrame f, List<AuditFinding> o)
    {
        var nodes = f.Nodes.Where(n => n.Interactive).ToList();
        for (var i = 0; i < nodes.Count; i++)
        for (var j = i + 1; j < nodes.Count; j++)
        {
            var (a, b) = (nodes[i], nodes[j]);
            if (IsAncestor(a.Path, b.Path) || IsAncestor(b.Path, a.Path)) continue;
            if (OverlapArea(a.Rect, b.Rect, Tolerance) <= 0) continue;
            if (AllowedOverlaps.Any(x => x.Allows(a, b))) continue;
            o.Add(Hard(f, NoOverlap, a, $"{Describe(a)} overlaps {Describe(b)} ({b.Path})"));
        }
    }

    private static bool IsAncestor(string a, string b) => b.StartsWith(a + "/", StringComparison.Ordinal);

    /// <summary>Area of the intersection after shrinking both rects by <paramref name="inset"/>.</summary>
    public static float OverlapArea(Box a, Box b, float inset = 0)
    {
        var w = Math.Min(a.Right - inset, b.Right - inset) - Math.Max(a.X + inset, b.X + inset);
        var h = Math.Min(a.Bottom - inset, b.Bottom - inset) - Math.Max(a.Y + inset, b.Y + inset);
        return w > 0 && h > 0 ? w * h : 0;
    }

    // ── Legible ──────────────────────────────────────────────────────────
    // Exceptions: printed text on a card miniature (the preview shows it full size); disabled
    // controls (WCAG 1.4.3 exempts inactive components); text behind an open modal (under the
    // scrim by design); text made invisible (alpha under 5%); board text the floating preview
    // covers (#77: hidden under it while it shows; the preview's own text is judged).
    private static void CheckLegible(AuditFrame f, List<AuditFinding> o)
    {
        var modal = f.Prompt?.ModalOpen == true || f.Nodes.Any(n => n.InModal);
        var overlays = f.Nodes.Where(n => n.Area == PreviewOverlayArea).ToList();
        foreach (var n in f.Nodes.Where(n => n.Role == AuditRole.Text && !n.OnCard && !string.IsNullOrWhiteSpace(n.Text)))
        {
            if (n.Foreground is { A: < 0.05f }) continue;
            if (modal && !n.InModal) continue;
            // Modal text is always judged: a modal sits over the preview layer.
            if (!n.InModal && overlays.Any(v => !IsAncestor(v.Path, n.Path) && Inside(Centre(n.Rect), v.Rect, 0))) continue;
            if (n.FontPx > 0 && n.FontPx < FontFloorPx)
                o.Add(Hard(f, FontFloor, n, $"{n.FontPx:0.#} px text (floor {FontFloorPx}): \"{Short(n.Text)}\""));
            if (n.Disabled || n.Foreground is not { } fg || n.Background is not { } bg) continue;
            var ratio = Contrast.Ratio(fg, bg);
            var need = Contrast.Required(n.FontLogicalPx);
            if (ratio < need - 0.005)
                o.Add(Hard(f, TextContrast, n, $"contrast {ratio:0.00}:1 (needs {need}:1), {fg} on {bg}: \"{Short(n.Text)}\""));
        }
    }

    // ── Answerable ───────────────────────────────────────────────────────
    private static void CheckAnswerable(AuditFrame f, List<AuditFinding> o)
    {
        if (f.Prompt is not { Pending: true } p) return;
        var at = new AuditNode("prompt", AuditRole.Other, f.Viewport);
        if (p.AnswerControls == 0)
            o.Add(Hard(f, Answerable, at, $"{p.Kind}: no enabled, visible, focusable control answers it"));
        if (!p.PrimaryVisible || string.IsNullOrWhiteSpace(p.PrimaryLabel))
            o.Add(Hard(f, Answerable, at, $"{p.Kind}: the primary action is hidden or unlabelled"));
        if (p.ModalOpen && !p.ModalHasFocus)
            o.Add(Hard(f, Answerable, at, $"{p.Kind}: the modal has no focused control"));
    }

    // ── Highlights match the prompt ─────────────────────────────────────
    /// <summary>The token each glow must be drawn in (fixed colour meaning).</summary>
    public static string ColourOf(CardGlow glow) => glow switch
    {
        CardGlow.Playable => "gold",
        CardGlow.Selectable or CardGlow.Chosen => "cyan",
        CardGlow.Attacking => "ember",
        CardGlow.Blocking => "green",
        _ => "",
    };

    private static bool Actionable(CardGlow g) => g is CardGlow.Playable or CardGlow.Selectable or CardGlow.Chosen;

    private static void CheckHighlights(AuditFrame f, List<AuditFinding> o)
    {
        foreach (var n in f.Nodes.Where(n => n.Role == AuditRole.Card))
        {
            if (n.Glow != CardGlow.None && n.GlowColour != ColourOf(n.Glow))
                o.Add(Hard(f, GlowColour, n, $"{n.Glow} glow drawn {Or(n.GlowColour)}, must be {ColourOf(n.Glow)}"));
            if (n.Dim && n.Clickable)
                o.Add(Hard(f, DimClickable, n, "a dimmed card is clickable"));
            if (f.AllowedGlows == null || n.Key is not Guid key || n.InModal) continue;
            if (n.Zone is not (BoardZone.Hand or BoardZone.Battlefield)) continue;
            var allowed = f.AllowedGlows.TryGetValue(key, out var set) ? set : NoneOnly;
            if (!allowed.Contains(n.Glow))
                o.Add(Hard(f, Highlights, n, $"glows {n.Glow}; the prompt allows {string.Join("/", allowed)}"));
            else if (n.Dim && allowed.Any(Actionable) && Actionable(n.Glow))
                o.Add(Hard(f, Highlights, n, "offered by the prompt but dimmed"));
        }
    }

    private static readonly IReadOnlySet<CardGlow> NoneOnly = new HashSet<CardGlow> { CardGlow.None };

    /// <summary>
    /// The glows each card may show for this view and prompt, from the view's highlights (which
    /// come only from ids the prompt carries) and the fixed colour meaning. Cards not listed may
    /// only show none.
    /// </summary>
    public static IReadOnlyDictionary<Guid, IReadOnlySet<CardGlow>> AllowedGlows(MatchView view, PromptModel? prompt)
    {
        ArgumentNullException.ThrowIfNull(view);
        var map = new Dictionary<Guid, IReadOnlySet<CardGlow>>();
        foreach (var card in view.Players.SelectMany(p => p.Battlefield).Concat(view.You.Hand))
        {
            var set = new HashSet<CardGlow>();
            switch (card.Highlight)
            {
                // A permanent whose only offered abilities are mana abilities does not glow (CardVisuals).
                case CardHighlight.Playable when IsBattlefield(view, card) && CardVisuals.IsManaOnly(card, prompt):
                    set.Add(CardGlow.None);
                    break;
                case CardHighlight.Playable:
                    set.Add(CardGlow.Playable);
                    // A declared attacker / assigned blocker stays clickable (to undo) in its state colour.
                    if (prompt is AttackersPrompt) set.Add(CardGlow.Attacking);
                    if (prompt is BlockersPrompt) set.Add(CardGlow.Blocking);
                    break;
                case CardHighlight.Selectable:
                    set.Add(CardGlow.Selectable);
                    set.Add(CardGlow.Chosen);
                    // Mana sources being chosen for a payment.
                    if (prompt is PayManaPrompt) set.Add(CardGlow.None);
                    break;
                case CardHighlight.Attacking:
                    set.Add(CardGlow.Attacking);
                    // An armed blocker's possible attackers are its targets (CombatGlow.AttackerToBlock).
                    if (prompt is BlockersPrompt) { set.Add(CardGlow.Selectable); set.Add(CardGlow.Chosen); }
                    break;
                default:
                    set.Add(CardGlow.None);
                    break;
            }
            // The card a payment is for glows ember while its spell is not on the stack yet.
            if (prompt is PayManaPrompt { PaysFor: { } pays } && pays.SourceCardId == card.InstanceId) set.Add(CardGlow.Attacking);
            // A planeswalker an attacker may attack (engine #3702 DefenderIds) is a target while that attacker waits for its defender.
            if (prompt is AttackersPrompt { Options: { } options } && options.Any(o => o.DefenderIds.Contains(card.InstanceId))) set.Add(CardGlow.Selectable);
            map[card.InstanceId] = set;
        }
        return map;
    }

    private static bool IsBattlefield(MatchView view, CardView card) =>
        view.Players.Any(p => p.Battlefield.Contains(card));

    // ── Nothing orphaned ─────────────────────────────────────────────────
    private static void CheckOrphans(AuditFrame f, List<AuditFinding> o)
    {
        var cards = f.Nodes.Where(n => n.Role == AuditRole.Card && !n.InModal).ToList();
        foreach (var n in cards)
        {
            if (Math.Abs(n.Rect.X) < 0.5f && Math.Abs(n.Rect.Y) < 0.5f)
                o.Add(Hard(f, Orphaned, n, "card node at (0,0)"));
            if (n.Moving) o.Add(Hard(f, Orphaned, n, "card still moving after the frame settled"));
            else if (n.OffTarget) o.Add(Hard(f, Orphaned, n, "card is not at the place its layout gave it"));
            if (n.Region is { } region && !Inside(Centre(n.Rect), region, 24))
                o.Add(Hard(f, Orphaned, n, $"card centre outside its {n.Zone} region {region}"));
        }
        foreach (var dup in cards.Where(n => n.Key != null).GroupBy(n => n.Key).Where(g => g.Count() > 1))
            o.Add(Hard(f, Orphaned, dup.First(), $"{dup.Count()} card nodes for one id {dup.Key}"));
    }

    private static (float X, float Y) Centre(Box b) => (b.CentreX, b.CentreY);

    private static bool Inside((float X, float Y) p, Box r, float slack) =>
        p.X >= r.X - slack && p.X <= r.Right + slack && p.Y >= r.Y - slack && p.Y <= r.Bottom + slack;

    private static string Describe(AuditNode n) => n.Role switch
    {
        AuditRole.Card => $"{n.Zone} card",
        AuditRole.Button => $"button \"{Short(n.Text)}\"",
        _ => n.Role.ToString().ToLowerInvariant(),
    };

    private static string Or(string s) => s.Length == 0 ? "without colour" : s;

    private static string Short(string? s) => s is null ? "" : s.Length <= 60 ? s.Replace('\n', ' ') : s[..57].Replace('\n', ' ') + "...";
}
