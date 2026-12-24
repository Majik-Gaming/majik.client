namespace Majik.Client.Ui.Layout;

/// <summary>A run of cards in a fan that belong together (a zone); groups are set apart by a gap.</summary>
public sealed record FanGroup(int Count, string? Label = null);

/// <summary>The fan screen for one canvas size (logical pixels): the header on top, the large preview
/// under it, the arc across the lower part and the buttons in the arc's hollow.</summary>
/// <param name="CentreX">The arc's circle: its centre is far below the window.</param>
/// <param name="CentreY">See <paramref name="CentreX"/>.</param>
/// <param name="Radius">To the bottom edge of a card at rest.</param>
/// <param name="CardWidth">A card at rest (unmagnified).</param>
/// <param name="CardHeight">See <paramref name="CardWidth"/>.</param>
/// <param name="Header">The eyebrow, title and sub-line.</param>
/// <param name="Preview">The large card: no fan card ever reaches it.</param>
/// <param name="ButtonsTop">Top of the button row, centred under the arc's middle.</param>
public sealed record FanGeometry(float CentreX, float CentreY, float Radius, float CardWidth, float CardHeight,
    Box Header, Box Preview, float ButtonsTop)
{
    /// <summary>The widest the arc opens over a dimmed board, and at the foot of a live one.</summary>
    public const float SpanDegrees = 50, CompactSpanDegrees = 30;

    /// <summary>The angle the arc opens.</summary>
    public float Span { get; init; } = SpanDegrees;

    public const float ButtonsHeight = 56;

    // Under the arc's middle, far enough that the cards curving down on both sides stay clear.
    private const float ButtonsDrop = 54;

    /// <summary>The focused card's size.</summary>
    public const float FocusScale = 1.3f;

    private const float Aspect = 156f / 218f;
    private const float HeaderTop = 12, HeaderHeight = 104, PreviewGap = 4, MaxPreviewWidth = 340, BottomMargin = 8;

    private const float CompactBottom = 6, MaxCompactPreview = 240;

    /// <summary>The lifts are designed for a 134 px card and grow with it.</summary>
    private float Unit => CardHeight / 134f;

    /// <summary>How far a choosable card rises out of the arc.</summary>
    public float RiseLift => 30 * Unit;

    public float SelectLift => 14 * Unit;

    // Kept clear above a focused card, over what it needs.
    private float Headroom => 22 * Unit;

    /// <summary>The room a fan keeps above the arc: for a choosable, focused, selected card.</summary>
    public float Reach => RiseLift + SelectLift + CardHeight * FocusScale + Headroom;

    /// <summary>A smaller, flatter fan along the foot of <paramref name="area"/> (the centre column),
    /// for a pick that also offers things on the board (#153): no header or buttons of its own (the
    /// action cluster has them), and the large preview left of the column, clear of the board's
    /// targets, only while a card is focused.</summary>
    public static FanGeometry Compact(Box area)
    {
        var cardHeight = Math.Clamp(area.Height * 0.14f, 104, 150);
        var cardWidth = cardHeight * Aspect;
        var half = CompactSpanDegrees / 2 * MathF.PI / 180;
        var reach = new FanGeometry(0, 0, 0, cardWidth, cardHeight, default, default, 0).Reach;
        var side = reach * MathF.Sin(half) + cardWidth * FocusScale / 2 + 8;
        var chord = Math.Max(cardWidth, Math.Min(area.Width - 2 * side, 1100));
        var radius = chord / (2 * MathF.Sin(half));
        var sag = radius * (1 - MathF.Cos(half));
        // As in <see cref="For"/>: the end cards' outer corners dip below the arc.
        var baseline = area.Bottom - CompactBottom - sag - cardWidth * FocusScale / 2 * MathF.Sin(half);
        var previewWidth = Math.Clamp(area.X - 2 * PreviewGap, 0, MaxCompactPreview);
        var previewHeight = previewWidth / Aspect;
        var preview = new Box(Math.Max(0, area.X - previewWidth - PreviewGap), area.Y + (area.Height - previewHeight) / 2, previewWidth, previewHeight);
        return new FanGeometry(area.CentreX, baseline + radius, radius, cardWidth, cardHeight, default, preview, baseline)
        {
            Span = CompactSpanDegrees,
        };
    }

    public static FanGeometry For(float width, float height)
    {
        var cardHeight = Math.Clamp(height * 0.175f, 140, 200);
        var cardWidth = cardHeight * Aspect;
        var half = SpanDegrees / 2 * MathF.PI / 180;
        // The end cards lean outwards: keep room for a magnified one beside the arc.
        var reach = new FanGeometry(0, 0, 0, cardWidth, cardHeight, default, default, 0).Reach;
        var side = reach * MathF.Sin(half) + cardWidth * FocusScale / 2 + 12;
        var chord = Math.Max(cardWidth, Math.Min(width - 2 * side, 1500));
        var radius = chord / (2 * MathF.Sin(half));
        var sag = radius * (1 - MathF.Cos(half));
        // The arc's middle sits as low as the end cards allow.
        var baseline = height - BottomMargin - sag - cardWidth * FocusScale / 2 * MathF.Sin(half);
        var header = new Box(0, HeaderTop, width, HeaderHeight);
        var top = header.Bottom + PreviewGap;
        var room = Math.Max(0, baseline - reach - PreviewGap - top);
        var previewWidth = Math.Min(MaxPreviewWidth, room * Aspect);
        var preview = new Box((width - previewWidth) / 2, top, previewWidth, previewWidth / Aspect);
        return new FanGeometry(width / 2, baseline + radius, radius, cardWidth, cardHeight, header, preview, baseline + ButtonsDrop);
    }
}

/// <summary>
/// The zone fan (#166, design 2026-12-06): N cards in order, left to right, along an arc across the
/// table. A Gaussian magnifier around the focused card gives the cards near it more of the arc and
/// grows them, from their feet, up to <see cref="FanGeometry.FocusScale"/>; the rest compress. The
/// magnifier is anchored: the focused card stays at its resting place along the arc and only grows
/// over the ground it already covers, so the card the pointer means (<see cref="CardUnder"/>) is
/// the card drawn under it. Godot-free: <c>game/match/FanView</c> draws it.
/// </summary>
public sealed class FanLayout
{
    /// <summary>The magnifier's width, in cards.</summary>
    private const double Sigma = 2.2, ScaleSigma = 1.6;

    private const double MaxBoost = 9;

    private readonly double[] _start; // arc length before each card at rest
    private readonly int[] _group;
    private readonly double _step, _gap, _total, _boost;

    public FanLayout(FanGeometry geometry, IReadOnlyList<FanGroup> groups)
    {
        ArgumentNullException.ThrowIfNull(geometry);
        ArgumentNullException.ThrowIfNull(groups);
        Geometry = geometry;
        Count = groups.Sum(g => g.Count);
        var filled = groups.Count(g => g.Count > 0);
        _gap = geometry.CardWidth * 0.6;
        var arc = (double)geometry.Radius * geometry.Span * Math.PI / 180;
        var gaps = Math.Max(0, filled - 1) * _gap;
        // A few cards sit side by side in the middle; many share the whole arc.
        _step = Count == 0 ? 0 : Math.Min((arc - gaps) / Count, geometry.CardWidth + 10);
        _total = Count * _step + gaps;
        _start = new double[Count];
        _group = new int[Count];
        double at = 0;
        var i = 0;
        for (var g = 0; g < groups.Count; g++)
        {
            if (groups[g].Count == 0) continue;
            if (i > 0) at += _gap;
            for (var k = 0; k < groups[g].Count; k++, i++, at += _step)
            {
                _start[i] = at;
                _group[i] = g;
            }
        }
        // As much extra room as the focused card needs to show most of itself.
        var target = geometry.CardWidth * 1.15;
        var spread = Math.Sqrt(Math.PI) * Sigma;
        _boost = Count == 0 || _step >= target ? 0
            : Math.Clamp((target * _total / _step - _total) / Math.Max(1, _total - target * spread), 0, MaxBoost);
    }

    public FanGeometry Geometry { get; }

    public int Count { get; }

    /// <summary>Which group card <paramref name="index"/> belongs to.</summary>
    public int GroupOf(int index) => _group[index];

    /// <summary>A card's share of the arc, <paramref name="distance"/> cards from the focus.</summary>
    public static double Weight(double distance, double boost) => 1 + boost * Math.Exp(-Math.Pow(distance / Sigma, 2));

    private double Rest(int i) => _start[i] + _step / 2;

    /// <summary>Where a group's label goes: the middle of its top edge, upright, over the foot of
    /// the middle of its cards at rest (their names are at the top; under the arc the labels of the
    /// end groups would run into the buttons). An end group's label, low on the arc, stops above the
    /// button row. Null for an empty group.</summary>
    public (float X, float Y)? LabelAnchor(int group)
    {
        var first = Array.IndexOf(_group, group);
        if (first < 0) return null;
        var last = Array.LastIndexOf(_group, group);
        var g = Geometry;
        var angle = ((Rest(first) + Rest(last)) / 2 - _total / 2) / g.Radius;
        var radius = g.Radius + LabelHeight;
        var y = (float)(g.CentreY - radius * Math.Cos(angle));
        // A compact fan has no buttons of its own (and no header).
        if (g.Header.Height > 0) y = Math.Min(y, g.ButtonsTop - LabelHeight - 2);
        return ((float)(g.CentreX + radius * Math.Sin(angle)), y);
    }

    // A group label's height: its foot sits on the arc, where its cards stand.
    private const float LabelHeight = 22;

    /// <summary>Where every card goes: <paramref name="focus"/> the card under the magnifier (null =
    /// none), <paramref name="risen"/> the cards lifted out of the arc, <paramref name="selected"/>
    /// the chosen ones (lifted further, over their neighbours).</summary>
    public IReadOnlyList<Placement> Place(int? focus, IReadOnlySet<int> risen, IReadOnlySet<int>? selected)
    {
        ArgumentNullException.ThrowIfNull(risen);
        var placed = new Placement[Count];
        if (Count == 0) return placed;
        int? f = focus is int v ? Math.Clamp(v, 0, Count - 1) : null;
        var mids = Magnified(f);
        for (var i = 0; i < Count; i++)
        {
            var near = f is int at ? Math.Exp(-Math.Pow((i - at) / ScaleSigma, 2)) : 0;
            placed[i] = Stand(i, mids[i], near, risen.Contains(i), selected?.Contains(i) == true);
        }
        return placed;
    }

    // One card, its middle "mid" along the arc, "near" the focus from 0 to 1.
    private Placement Stand(int i, double mid, double near, bool risen, bool chosen)
    {
        var g = Geometry;
        var angle = (mid - _total / 2) / g.Radius;
        var scale = 1 + (FanGeometry.FocusScale - 1) * near;
        // The magnifier never lifts a card: one that left the arc would leave the pointer behind.
        var lift = (risen ? g.RiseLift : 0) + (chosen ? g.SelectLift : 0);
        var (width, height) = (g.CardWidth * scale, g.CardHeight * scale);
        // Up the card from the arc: its lift, then half its height to the centre.
        var radius = g.Radius + lift + height / 2;
        var x = g.CentreX + radius * Math.Sin(angle);
        var y = g.CentreY - radius * Math.Cos(angle);
        // The focused card is always on top (what the pointer chose is what it clicks); a chosen
        // one is over its neighbours.
        var z = i + (int)Math.Round(near * 100) + (chosen ? 20 : 0);
        return new Placement(new Box((float)(x - width / 2), (float)(y - height / 2), (float)width, (float)height),
            (float)(angle * 180 / Math.PI), z);
    }

    // Each card's middle along the arc under the magnifier. Both sides of the focus are squeezed
    // separately, so the focus keeps its resting place.
    private double[] Magnified(int? focus)
    {
        var mids = new double[Count];
        if (focus is not int f || _boost <= 0)
        {
            for (var i = 0; i < Count; i++) mids[i] = Rest(i);
            return mids;
        }
        var weighted = new double[Count]; // each card's start in weighted length
        var width = new double[Count];
        double sum = 0, restEnd = 0;
        for (var i = 0; i < Count; i++)
        {
            sum += _start[i] - restEnd; // a gap, unmagnified
            restEnd = _start[i] + _step;
            weighted[i] = sum;
            width[i] = _step * Weight(i - f, _boost);
            sum += width[i];
        }
        var pivot = weighted[f] + width[f] / 2;
        var anchor = Rest(f);
        for (var i = 0; i < Count; i++)
        {
            var x = weighted[i] + width[i] / 2;
            mids[i] = x <= pivot ? x * anchor / pivot : anchor + (x - pivot) * (_total - anchor) / (sum - pivot);
        }
        return mids;
    }

    /// <summary>The card the pointer at (x, y) means, or null: of the cards that would cover the
    /// point once magnified, the one whose resting place is nearest its angle. The one answer for the
    /// magnifier, the preview and a click. It takes no account of where the cards are now, so the
    /// magnifier never feeds back into it and a resting pointer keeps its card.</summary>
    public int? CardUnder(float x, float y, IReadOnlySet<int> risen, IReadOnlySet<int>? selected)
    {
        ArgumentNullException.ThrowIfNull(risen);
        var g = Geometry;
        var at = Math.Atan2(x - g.CentreX, g.CentreY - y) * g.Radius + _total / 2;
        int? best = null;
        var nearest = double.MaxValue;
        for (var i = 0; i < Count; i++)
        {
            var distance = Math.Abs(Rest(i) - at);
            if (distance < nearest && Covers(Stand(i, Rest(i), 1, risen.Contains(i), selected?.Contains(i) == true), x, y))
                (best, nearest) = (i, distance);
        }
        return best;
    }

    /// <summary>The point that focuses card <paramref name="index"/> and lies on it once focused:
    /// where a pointer (or the debug driver) goes to click it.</summary>
    /// <param name="index">The card.</param>
    /// <param name="up">How far up the card from the arc, as a share of its height at rest.</param>
    public (float X, float Y) AnchorOf(int index, float up = 0.8f)
    {
        var g = Geometry;
        var angle = (Rest(index) - _total / 2) / g.Radius;
        var radius = g.Radius + g.CardHeight * up;
        return ((float)(g.CentreX + radius * Math.Sin(angle)), (float)(g.CentreY - radius * Math.Cos(angle)));
    }

    /// <summary>The topmost placement covering (x, y), following each card's rotation.</summary>
    public static int? HitTest(IReadOnlyList<Placement> placed, float x, float y)
    {
        ArgumentNullException.ThrowIfNull(placed);
        int? best = null;
        for (var i = 0; i < placed.Count; i++)
            if (Covers(placed[i], x, y) && (best is not int b || placed[i].Z >= placed[b].Z)) best = i;
        return best;
    }

    private static bool Covers(Placement p, float x, float y)
    {
        var a = -p.RotationDegrees * MathF.PI / 180;
        float dx = x - p.Rect.CentreX, dy = y - p.Rect.CentreY;
        var localX = dx * MathF.Cos(a) - dy * MathF.Sin(a);
        var localY = dx * MathF.Sin(a) + dy * MathF.Cos(a);
        return MathF.Abs(localX) <= p.Rect.Width / 2 && MathF.Abs(localY) <= p.Rect.Height / 2;
    }
}
