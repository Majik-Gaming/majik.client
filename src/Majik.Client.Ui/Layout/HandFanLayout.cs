namespace Majik.Client.Ui.Layout;

/// <summary>
/// The hand fanned over the bottom edge (RealCards.dc.html): cards overlap, tilt outward a few
/// degrees and follow a shallow arc. Cards that can be played now sit a little higher; the
/// hovered card rises fully into view and is drawn on top.
/// </summary>
public static class HandFanLayout
{
    public const float MaxTiltDegrees = 6f;
    public const float LiftPlayable = 26f;
    public const float LiftHover = 70f;
    public const float ArcDepth = 18f;

    /// <summary>The hovered or focused card is raised, upright and this much larger (board E).</summary>
    public const float HoverScale = 1.12f;

    /// <summary>Each covered card keeps at least this much of its left edge in view, wide enough
    /// for the strip tab (mana cost, then the start of the name). Holds for up to 10 cards in a
    /// band at least 600 px wide; cards shrink to <see cref="MinCardScale"/> first.</summary>
    public const float MinVisibleStrip = 52f;

    public const float MinCardScale = 0.75f;

    /// <summary>At rest, at least this much of every card (from its top, measured at its lowest
    /// corner) stays above the window's bottom edge: the name line, the art and the type line.</summary>
    public const float MinRestVisible = 0.62f;

    /// <summary>How much of the card, measured down from its top edge, is above
    /// <paramref name="visibleBottom"/>. A tilted card (rotated about its centre) is measured at
    /// the corner that hangs lowest.</summary>
    public static float VisibleFraction(Placement p, float visibleBottom)
    {
        var a = MathF.Abs(p.RotationDegrees) * MathF.PI / 180f;
        var r = p.Rect;
        var centreY = r.Y + r.Height / 2;
        // A point a fraction f down the card, at its lower side: centre + (f - 0.5) h cos a + (w / 2) sin a.
        var f = ((visibleBottom - centreY - r.Width / 2 * MathF.Sin(a)) / (r.Height * MathF.Cos(a))) + 0.5f;
        return Math.Clamp(f, 0f, 1f);
    }

    /// <param name="count">Cards in hand.</param>
    /// <param name="region">The hand's band; cards are centred in it and their tops start at its top.</param>
    /// <param name="cardWidth">Base card width.</param>
    /// <param name="cardHeight">Base card height.</param>
    /// <param name="lifted">Per card: playable now (raised a little).</param>
    /// <param name="hoverIndex">The hovered card, or -1.</param>
    /// <param name="minOverlap">Cards always overlap by at least this much.</param>
    public static IReadOnlyList<Placement> Arrange(int count, Box region, float cardWidth, float cardHeight,
        IReadOnlyList<bool>? lifted = null, int hoverIndex = -1, float minOverlap = 24f, float? visibleBottom = null)
    {
        if (count <= 0) return [];
        // Step between card origins: overlap at least minOverlap, more when the hand is wide.
        var step = cardWidth - minOverlap;
        if (count > 1 && cardWidth + step * (count - 1) > region.Width)
        {
            step = (region.Width - cardWidth) / (count - 1);
            if (step < MinVisibleStrip)
            {
                // Shrink the cards (not below MinCardScale) before covering the strips further.
                var w = Math.Max(cardWidth * MinCardScale, region.Width - MinVisibleStrip * (count - 1));
                cardHeight *= w / cardWidth;
                cardWidth = w;
                step = Math.Max(12f, (region.Width - cardWidth) / (count - 1));
            }
        }
        var total = cardWidth + step * (count - 1);
        var left = region.X + (region.Width - total) / 2;
        var mid = (count - 1) / 2f;
        var result = new Placement[count];
        for (var i = 0; i < count; i++)
        {
            var t = count == 1 ? 0 : (i - mid) / Math.Max(mid, 1f); // -1 .. 1
            var tilt = MaxTiltDegrees * t;
            var y = region.Y + ArcDepth * t * t;
            if (lifted != null && i < lifted.Count && lifted[i]) y -= LiftPlayable;
            var z = i;
            var box = new Box(left + step * i, y, cardWidth, cardHeight);
            if (i == hoverIndex)
            {
                // Raised, upright, enlarged about its centre line, kept inside the band.
                var w = cardWidth * HoverScale;
                var h = cardHeight * HoverScale;
                var x = Math.Clamp(box.CentreX - w / 2, region.X, Math.Max(region.X, region.Right - w));
                box = new Box(x, region.Y - LiftHover - (h - cardHeight), w, h);
                tilt = 0;
                z = count + 1;
            }
            result[i] = new Placement(box, tilt, z);
        }
        if (visibleBottom is { } bottom)
        {
            // Raise the whole fan (all but a hovered card, which is already up) until every card
            // shows at least MinRestVisible.
            var raise = 0f;
            for (var i = 0; i < count; i++)
                if (i != hoverIndex && VisibleFraction(result[i], bottom) < MinRestVisible)
                {
                    var a = MathF.Abs(result[i].RotationDegrees) * MathF.PI / 180f;
                    var r = result[i].Rect;
                    var need = r.Y + r.Height / 2 + r.Width / 2 * MathF.Sin(a) + (MinRestVisible - 0.5f) * r.Height * MathF.Cos(a) - bottom;
                    raise = Math.Max(raise, need);
                }
            if (raise > 0)
                for (var i = 0; i < count; i++)
                    if (i != hoverIndex)
                        result[i] = result[i] with { Rect = result[i].Rect with { Y = result[i].Rect.Y - raise } };
        }
        return result;
    }

    /// <summary>The fan while a prompt picks cards in the hand: every card keeps its place whatever
    /// is picked or under the pointer, so each click takes exactly the card pointed at. No card is
    /// raised or enlarged by hover (the floating preview shows it); a picked card only moves straight
    /// up by <see cref="LiftPlayable"/>, and draw order stays left to right.</summary>
    public static IReadOnlyList<Placement> ArrangePicking(IReadOnlyList<bool> picked, Box region,
        float cardWidth, float cardHeight, float? visibleBottom = null)
    {
        ArgumentNullException.ThrowIfNull(picked);
        return Arrange(picked.Count, region, cardWidth, cardHeight, visibleBottom: visibleBottom)
            .Select((p, i) => picked[i] ? p with { Rect = p.Rect with { Y = p.Rect.Y - LiftPlayable } } : p)
            .ToList();
    }
}

/// <summary>The stack as a column of cards at the right, top object first and frontmost;
/// lower objects peek out below it, compressing when the column runs out of room.</summary>
public static class StackLayout
{
    private const float MaxTilt = 3f;

    /// <param name="anchorY">When set (Nightglass board E), the top object is centred on this line
    /// (the combat line) at the right of the column, and older objects fan upward behind it; the
    /// whole stack shifts or compresses only to stay inside the column.</param>
    public static IReadOnlyList<Placement> Arrange(int count, Box region, float cardWidth, float cardHeight, float peek = 46f, float? anchorY = null)
    {
        if (count <= 0) return [];
        var scale = Math.Min(1f, region.Width / cardWidth);
        var w = cardWidth * scale;
        var h = cardHeight * scale;
        // Tilted cards poke out of their rect by up to this much (rotation about the centre), so
        // the column is inset by it and nothing rises over the caption above it.
        var a = MaxTilt * MathF.PI / 180f;
        var pokeY = (w * MathF.Sin(a) + h * MathF.Cos(a) - h) / 2;
        var pokeX = (w * MathF.Cos(a) + h * MathF.Sin(a) - w) / 2;
        if (w + 2 * pokeX > region.Width)
        {
            var s = region.Width / (w + 2 * pokeX);
            w *= s; h *= s; pokeX *= s; pokeY *= s;
        }
        var room = region.Height - h - 2 * pokeY;
        var step = count > 1 ? Math.Min(peek, Math.Max(10f, room / (count - 1))) : 0;
        if (anchorY is { } anchor)
        {
            var right = region.Right - pokeX - 4;
            var span = step * (count - 1);
            // Top card centred on the line, older ones above it; keep the whole fan in the column.
            var topCard = anchor - h / 2;
            topCard = Math.Min(topCard, region.Bottom - pokeY - h);
            topCard = Math.Max(topCard, region.Y + pokeY + span);
            var placed = new Placement[count];
            for (var i = 0; i < count; i++)
            {
                var tilt = i == 0 ? MaxTilt : (i % 2 == 0 ? 1.5f : -1.5f);
                placed[i] = new Placement(new Box(right - w, topCard - step * i, w, h), tilt, count - i);
            }
            return placed;
        }
        var x = region.X + (region.Width - w) / 2;
        var top = region.Y + pokeY;
        var result = new Placement[count];
        for (var i = 0; i < count; i++)
        {
            // i = 0 is the top of the stack: drawn last (highest z), at the top of the column.
            var tilt = i == 0 ? MaxTilt : (i % 2 == 0 ? 1.5f : -1.5f);
            result[i] = new Placement(new Box(x, top + step * i, w, h), tilt, count - i);
        }
        return result;
    }
}
