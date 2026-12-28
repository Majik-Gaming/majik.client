using Godot;
using Majik.Client.Presentation.Cards;
using Majik.Client.Presentation.Match;
using Majik.Client.Presentation.Prompts;
using Majik.Client.Ui.Board;
using Majik.Client.Ui.Layout;
using Majik.Client.Ui.Interaction;
using Majik.Client.Game.Theme;

namespace Majik.Client.Game.Table;

/// <summary>What the active prompt controller adds to the board's default look.</summary>
public interface IBoardOverlay
{
    CardLook Look(CardView card, BoardZone zone, CardLook fallback) => fallback;

    /// <summary>A pill under the card ("Attacking", "Blocking", "Target").</summary>
    (string? Text, CardGlow Colour) Tag(CardView card, BoardZone zone) => (null, CardGlow.None);

    CardLook StackLook(StackItemView item, CardLook fallback) => fallback;

    /// <summary>Whether the prompt has picked this permanent (it leaves its pile); null: it takes no
    /// pick of it.</summary>
    bool? Picked(Guid permanentId) => null;
}

/// <summary>No additions.</summary>
public sealed class NoOverlay : IBoardOverlay
{
    public static readonly NoOverlay Instance = new();
}

/// <summary>
/// The card layer of the match screen. Every visible card is one <see cref="CardNode"/> keyed
/// by its instance id (stack objects by their stack id), so a card persists across view
/// changes and glides between zones. Positions come from region controls laid out by
/// containers in the match screen and the pure layouts in <c>Majik.Client.Ui.Layout</c>.
/// The view model is the truth: a change that arrives mid-animation snaps to the new state.
/// </summary>
public partial class BoardView : Control
{
    private enum Pass { None, Glide, Animate, Snap }

    private readonly Dictionary<Guid, CardNode> _nodes = new();
    private readonly HashSet<CardNode> _inFlight = new();
    private MatchView? _view;
    private PlayerView _shown = PlayerView.Empty(Guid.Empty);
    private PromptModel? _prompt;
    private IBoardOverlay _overlay = NoOverlay.Instance;
    private Pass _pending;
    private readonly HashSet<Guid> _cueDepartures = [];
    private readonly HashSet<Guid> _phasingOut = [];
    private readonly HashSet<Guid> _phasingIn = [];
    private readonly HashSet<CardNode> _phasingFades = [];
    private bool _first = true, _switchedSeat;
    private Guid? _hoverKey;

    /// <summary>The hand card held by the pointer or keyboard focus (ringed; scenarios).</summary>
    public Guid? HoverKey => _hoverKey;

    /// <summary>The card the last mouse or key click went to (scenarios).</summary>
    public Guid? LastClicked { get; private set; }

    /// <summary>The hand's cards: the preview keeps off them, so the card to point at next stays
    /// in view.</summary>
    public IEnumerable<CardNode> HandCards => _nodes.Values.Where(n => n.Zone == BoardZone.Hand && !n.Leaving);

    public BoardView()
    {
        MouseFilter = MouseFilterEnum.Ignore;
    }

    public required ICardInfoService Cards { get; init; }
    public required Control ShownLands { get; init; }

    /// <summary>Where the shown player's land row must stop (global x): the left edge of their hidden
    /// hand and its count, which hang over the top edge. Null: the full width.</summary>
    public Func<float?>? ShownLandsLimit { get; init; }
    public required Control ShownFront { get; init; }
    public required Control YourFront { get; init; }
    public required Control YourLands { get; init; }
    public required Control HandBand { get; init; }

    /// <summary>The half rows (#34) of permanents that are neither creatures nor lands, between
    /// each player's land and creature ranks; zero height while empty.</summary>
    public Control? ShownOthers { get; init; }
    public Control? YourOthers { get; init; }

    /// <summary>The shown player's hidden-hand row: a revealed card (CR 701.20) is a node in its box there.</summary>
    public HiddenHandRow? ShownHand { get; init; }
    public required Control StackColumn { get; init; }

    /// <summary>Where a player's commander is drawn while it is in the command zone (#187): the room
    /// on their plate, or null while their plate shows none (a short plate).</summary>
    public Func<Guid, Control?>? CommandRegion { get; init; }

    /// <summary>A region outside the board moved (a plate's command zone): place its cards again.</summary>
    public void Relayout() => Request(Pass.Glide);

    /// <summary>Where a card that left the board went (a plate's grave / exile button), or null.</summary>
    public Func<Guid, MatchView, Vector2?> Destination { get; set; } = (_, _) => null;

    /// <summary>Where a newly drawn card comes from (your library), or null.</summary>
    public Func<Vector2?> DrawOrigin { get; set; } = () => null;

    public event Action<CardNode, MouseButton>? CardClicked;

    /// <summary>The pointer entered (node) or left (null) a card.</summary>
    public event Action<CardNode?>? HoverChanged;

    /// <summary>Cards were placed (arrows follow).</summary>
    public event Action? LaidOut;

    /// <summary>Where the top stack object is laid out (board coordinates), or null.</summary>
    public Box? StackTop { get; private set; }

    /// <summary>The top edge of the highest stack entry (older entries fan upward), board coordinates.</summary>
    public float StackHighest { get; private set; }

    public override void _Ready()
    {
        GetViewport().SizeChanged += () => Request(Pass.Snap);
        Resized += () => Request(Pass.Snap);
        // A region the containers move or resize after the first layout (the stack column once
        // its caption appears, the hand band) re-places its cards.
        foreach (var region in new[] { ShownLands, ShownOthers, ShownFront, YourFront, YourOthers, YourLands, HandBand, StackColumn })
            if (region != null) region.ItemRectChanged += () => Request(Pass.Glide);
    }

    /// <summary>A spell left the stack because it was countered: flash and fade it there.</summary>
    public void MarkCountered(Guid stackId)
    {
        if (_nodes.TryGetValue(stackId, out var n)) n.Countered = true;
    }

    /// <summary>A short pulse on a card (a triggered ability's source).</summary>
    public void Pulse(Guid key) => NodeOf(key)?.PulseOnce();

    /// <summary>Show <paramref name="view"/>; positions settle next frame, after containers sort.</summary>
    /// <param name="shown">The other player whose battlefield and hand are drawn across from the
    /// viewer's (<c>Ui.Board.TableFocus</c>); the rest of the table is on the plates.</param>
    public void Render(MatchView view, PlayerView shown, PromptModel? prompt, IBoardOverlay overlay,
        bool snap = false, IEnumerable<Guid>? cueDepartures = null, IReadOnlyList<Majik.Core.Api.Dtos.EventDto>? phasing = null)
    {
        if (_view is { } previous && (previous.GameId != view.GameId || previous.ViewerId != view.ViewerId))
        {
            foreach (var old in _nodes.Values.Concat(_inFlight)) old.Retire();
            _nodes.Clear();
            _inFlight.Clear();
            _cueDepartures.Clear();
            _phasingOut.Clear();
            _phasingIn.Clear();
            _phasingFades.Clear();
            _hoverKey = null;
            _laidOut = null;
            _first = true;
        }
        if (_view != null && _shown.Id != shown.Id)
        {
            _switchedSeat = true;
            foreach (var flight in _inFlight) flight.Retire();
        }
        _view = view;
        _shown = shown;
        _prompt = prompt;
        _overlay = overlay;
        if (cueDepartures != null) _cueDepartures.UnionWith(cueDepartures);
        foreach (var e in phasing ?? [])
            (e.Type == PhasingEvents.Out ? _phasingOut : _phasingIn).UnionWith(PhasingEvents.Ids(e));
        Request(_first || _switchedSeat || snap ? Pass.Snap : Pass.Animate);
        _first = false;
    }

    /// <summary>Overlay changed (selection, hover): restyle without moving.</summary>
    public void Restyle(IBoardOverlay overlay)
    {
        _overlay = overlay;
        Request(Pass.Glide);
    }

    private void Request(Pass pass)
    {
        if (pass > _pending) _pending = pass;
    }

    // Where the hand's cards were drawn last frame, and whether the hover below is from their moving.
    private int _handDrawn;
    private bool _handMovedHover;

    // Godot looks for the card under the pointer only when the pointer moves. A hand that moves under
    // a resting one (a card drawn or played, the window resized, a slide) is looked at again, so the
    // card ringed and previewed stays the one a click takes.
    private void FollowRestingPointer()
    {
        var drawn = new HashCode();
        foreach (var n in HandCards) drawn.Add((n.Key, n.Position, n.Rotation, n.Scale));
        var now = drawn.ToHashCode();
        if (now == _handDrawn) return;
        _handDrawn = now;
        // Only for a pointer on the hand, or still holding a card of it: what it rests on elsewhere
        // (a stack entry and its preview) is not the hand's to change.
        var mouse = GetViewport().GetMousePosition();
        var holds = _hoverKey != null && GetViewport().GuiGetHoveredControl() is CardNode held && held.Key == _hoverKey;
        if (!holds && !HandCards.Any(n => new Rect2(Vector2.Zero, n.Size).HasPoint(n.GetGlobalTransformWithCanvas().AffineInverse() * mouse)))
            return;
        _handMovedHover = true;
        GetViewport().UpdateMouseCursorState();
        _handMovedHover = false;
    }

    public override void _Process(double delta)
    {
        FollowRestingPointer();
        if (_pending == Pass.None || _view == null) return;
        var pass = _pending;
        _pending = Pass.None;
        Layout(pass);
        _switchedSeat = false;
        _cueDepartures.Clear();
        _phasingOut.Clear();
        _phasingIn.Clear();
    }

    /// <summary>The cards Tab visits, in layout order (rows, then the hand left to right, then
    /// the stack), not draw order: a focused hand card is raised to the front of the draw order,
    /// so Godot's default Tab order (tree order) would skip cards. Read when Match links its Tab
    /// ring; a card's focusability can change after the layout (a cancelled cast back in hand).</summary>
    public IEnumerable<CardNode> TabOrder => _linkOrder.Where(n => IsInstanceValid(n) && !n.Leaving && n.FocusMode == FocusModeEnum.All && n.IsVisibleInTree());

    private List<CardNode> _linkOrder = new();

    /// <summary>The view the board last laid out (where a card was before this layout).</summary>
    private MatchView? _laidOut;

    private void LinkFocus(IEnumerable<CardNode> layoutOrder) => _linkOrder = layoutOrder.ToList();

    private readonly Dictionary<Guid, string?> _pileOf = new();
    private readonly Dictionary<Guid, Box> _regionOf = new();

    /// <summary>Audit: the region (board coordinates) the last layout put this card in.</summary>
    public Box? RegionOf(Guid key) => _regionOf.TryGetValue(key, out var b) ? b : null;

    /// <summary>Audit: every live card node (not leaving).</summary>
    public IEnumerable<CardNode> LiveNodes => GetChildren().OfType<CardNode>().Where(n => !n.Leaving);

    public CardNode? NodeOf(Guid key) => _nodes.TryGetValue(key, out var n) && !n.Leaving ? n : null;

    /// <summary>Where a card rests, as drawn (its placement turned by its rotation: the bounding box), in this
    /// control's coordinates; what a stack arrow starts on and ends on (#148).</summary>
    public Rect2? RectOf(Guid key)
    {
        if (NodeOf(key) is not { Target: { } p }) return null;
        var centre = new Vector2(p.Rect.CentreX, p.Rect.CentreY);
        var turn = Mathf.DegToRad(p.RotationDegrees);
        var half = new Vector2(p.Rect.Width, p.Rect.Height) / 2;
        var corners = new[] { new Vector2(-half.X, -half.Y), new Vector2(half.X, -half.Y), new Vector2(-half.X, half.Y), half }.Select(c => centre + c.Rotated(turn)).ToList();
        var min = new Vector2(corners.Min(c => c.X), corners.Min(c => c.Y));
        return new Rect2(min, new Vector2(corners.Max(c => c.X), corners.Max(c => c.Y)) - min);
    }

    /// <summary>Centre of a card's resting place in this control's coordinates.</summary>
    public Vector2? CentreOf(Guid key) => NodeOf(key) is { } n ? n.RestCentre ?? n.Position + n.PivotOffset : null;

    // How much of each card a row shows, as a fraction of its full width: its scale, or less when
    // the cards overlap (the narrowest step between neighbours).
    private static float Shown(RowArrangement row, float cardWidth)
    {
        if (row.Slots.Count == 0) return 0; // no room at all (a row with no height places nothing)
        var shown = row.Scale;
        for (var i = 1; i < row.Slots.Count; i++)
            shown = Math.Min(shown, (row.Slots[i].Top.X - row.Slots[i - 1].Top.X) / cardWidth);
        return shown;
    }

    private static Box Union(Box a, Box b)
    {
        float x = Math.Min(a.X, b.X), y = Math.Min(a.Y, b.Y);
        return new Box(x, y, Math.Max(a.Right, b.Right) - x, Math.Max(a.Bottom, b.Bottom) - y);
    }

    private Box BoxOf(Control region)
    {
        var r = region.GetGlobalRect();
        var o = GetGlobalRect().Position;
        return new Box(r.Position.X - o.X, r.Position.Y - o.Y, r.Size.X, r.Size.Y);
    }

    private readonly record struct Want(Guid Key, CardView? Card, StackItemView? Item, BoardZone Zone,
        Placement Place, int Z, bool Visible, string? Pile, bool Compact = false);

    // Quiet markers (#34, round 8): the planeswalker spot gets a faint dashed outline and a hairline
    // between it and the creatures; the half row a faint rail under its tiles. Drawn under the cards,
    // on every table (the arena's ghost-slot style).
    private readonly List<(Rect2 Rect, bool Spot)> _markers = new();
    private readonly Dictionary<(int Row, int Variant), (RowShape Shape, RowSlot[] Slots, RowArrangement Layout)> _rows = new();
    private readonly record struct RowShape(Box Box, Vector2 Size, float Gap, RowAlign Align);
    private (Box Band, Vector2 Size, float Bottom, bool Picking, bool[] Lifted, IReadOnlyList<Placement> Layout)? _handLayout;
    private ((int Count, Box Column, float CombatLine) Shape, IReadOnlyList<Placement> Layout)? _stackLayout;

    internal static int Layouts { get; private set; }

    private RowArrangement ArrangeRow(int row, int variant, RowShape shape, RowSlot[] slots)
    {
        if (_rows.TryGetValue((row, variant), out var old) && old.Shape == shape && slots.SequenceEqual(old.Slots))
            return old.Layout;
        var layout = RowLayout.Arrange(slots, shape.Box, shape.Size.X, shape.Size.Y, shape.Gap, 0.55f, shape.Align);
        _rows[(row, variant)] = (shape, slots, layout);
        Layouts++;
        return layout;
    }

    private IReadOnlyList<Placement> ArrangeHand(Box band, float bottom, bool picking, bool[] lifted)
    {
        if (_handLayout is { } old && old.Band == band && old.Size == Tokens.CardHand && old.Bottom == bottom
            && old.Picking == picking && lifted.SequenceEqual(old.Lifted)) return old.Layout;
        var layout = picking
            ? HandFanLayout.ArrangePicking(lifted, band, Tokens.CardHand.X, Tokens.CardHand.Y, bottom)
            : HandFanLayout.Arrange(lifted.Length, band, Tokens.CardHand.X, Tokens.CardHand.Y, lifted, visibleBottom: bottom);
        _handLayout = (band, Tokens.CardHand, bottom, picking, lifted, layout);
        Layouts++;
        return layout;
    }

    private IReadOnlyList<Placement> ArrangeStack(int count, Box column, float combatLine)
    {
        var shape = (count, column, combatLine);
        if (_stackLayout is { } old && old.Shape == shape) return old.Layout;
        var layout = StackLayout.Arrange(count, column, Tokens.CardStack.X, Tokens.CardStack.Y, anchorY: combatLine);
        _stackLayout = (shape, layout);
        Layouts++;
        return layout;
    }

    /// <summary>Audit / tests: the marker rectangles of the last layout (spot = planeswalker spot).</summary>
    public IReadOnlyList<(Rect2 Rect, bool Spot)> MarkerRects => _markers;

    private void Markers(List<Want> wants)
    {
        var markers = new List<(Rect2 Rect, bool Spot)>(4);
        void Add(int from, int to, bool spot)
        {
            var rects = wants.Where(w => w.Visible && w.Zone == BoardZone.Battlefield && w.Z >= from && w.Z < to).Select(w => w.Place.Rect).ToList();
            if (rects.Count == 0) return;
            float x = rects.Min(r => r.X), y = rects.Min(r => r.Y), r = rects.Max(r => r.Right), b = rects.Max(r => r.Bottom);
            var pad = spot ? Tokens.SpotMarkerPad : Tokens.RailPad;
            markers.Add((new Rect2(x - pad, y - pad, r - x + 2 * pad, b - y + 2 * pad), spot));
        }
        // z bases: half rows 1500 / 3500, planeswalker spots 2600 / 3600 (Layout).
        Add(1500, 1600, false);
        Add(3500, 3600, false);
        Add(2600, 3000, true);
        Add(3600, 4000, true);
        if (_markers.SequenceEqual(markers)) return;
        _markers.Clear();
        _markers.AddRange(markers);
        QueueRedraw();
    }

    public override void _Draw()
    {
        foreach (var (rect, spot) in _markers)
        {
            if (spot)
            {
                Dashed(rect, Tokens.SpotMarker);
                var x = rect.End.X + Tokens.AttackableGap / 2 - Tokens.SpotMarkerPad;
                DrawLine(new Vector2(Mathf.Round(x) + 0.5f, rect.Position.Y + 8), new Vector2(Mathf.Round(x) + 0.5f, rect.End.Y - 8), Tokens.SpotMarker, 1);
            }
            else
                DrawStyleBox(NightglassTheme.Box(Tokens.RailFill, Tokens.RailLine, 1, Tokens.RailRadius), rect);
        }
    }

    private void Dashed(Rect2 r, Color c)
    {
        const float dash = 6, gap = 5;
        void Line(Vector2 a, Vector2 b)
        {
            var len = a.DistanceTo(b);
            var dir = (b - a) / len;
            for (float t = 0; t < len; t += dash + gap)
                DrawLine(a + dir * t, a + dir * Mathf.Min(len, t + dash), c, 1);
        }
        var p = new Vector2(Mathf.Round(r.Position.X) + 0.5f, Mathf.Round(r.Position.Y) + 0.5f);
        var e = new Vector2(Mathf.Round(r.End.X) - 0.5f, Mathf.Round(r.End.Y) - 0.5f);
        Line(p, new Vector2(e.X, p.Y)); Line(new Vector2(e.X, p.Y), e); Line(e, new Vector2(p.X, e.Y)); Line(new Vector2(p.X, e.Y), p);
    }

    /// <summary>The pill under a card: the prompt's tag, else a fact from the state.</summary>
    private (string? Text, CardGlow Colour) TagOf(CardView card, BoardZone zone)
    {
        var (tag, colour) = _overlay.Tag(card, zone);
        if (tag == null && card.SummoningSick && card.IsCreature && zone == BoardZone.Battlefield && _prompt is AttackersPrompt
            && _view!.You.NonLands.Contains(card))
        {
            tag = "Came in this turn";
            colour = CardGlow.None;
        }
        if (tag == null && card.IsFaceDown && zone == BoardZone.Battlefield)
        {
            tag = card.FaceDownCard != null ? "Face-down · yours to see" : "Face-down";
            colour = CardGlow.None;
        }
        // Your card another player can see now (CR 701.20, from the state only).
        if (tag == null && card.IsRevealed && zone == BoardZone.Hand)
        {
            tag = "Revealed";
            colour = CardGlow.None;
        }
        if (tag == null && zone == BoardZone.Battlefield && card.ChosenCardName is { } chosen)
            return (chosen, CardGlow.None);
        return (tag, colour);
    }

    private void Layout(Pass pass)
    {
        var view = _view!;
        var wants = new List<Want>();
        var yourTagged = view.You.Creatures.Concat(view.You.Attackables).Any(c => TagOf(c, BoardZone.Battlefield).Text != null);
        _pileOf.Clear();
        _regionOf.Clear();
        // The pile the keyboard focus is on, to keep it there when its top member is picked.
        var focused = GetViewport().GuiGetFocusOwner() is CardNode f && _nodes.ContainsValue(f) ? f : null;
        var targeted = LandGroups.Targeted(view);
        var piled = new List<LandGroup>();

        void Row(IReadOnlyList<CardView> cards, Control region, Vector2 size, float gap, RowAlign align, int zBase, Box? at = null)
        {
            var compact = region == ShownOthers || region == YourOthers;
            // Identical lands, and identical tokens or other permanents in the half row, pile up with a count.
            var piles = region == ShownLands || region == YourLands || compact
                ? LandGroups.Group(cards, id => _overlay.Picked(id) == true, targeted)
                : cards.Select(c => new LandGroup([c])).ToList();
            piled.AddRange(piles.Where(p => p.Total > 1));
            // A pile the prompt picks from holds the places of both its halves (null: the empty one), so
            // a pick or its undo slides nothing under the pointer.
            var places = LandGroups.Places(piles, p => p.Total > 1 && p.Members.Any(m => _overlay.Picked(m.InstanceId) != null));
            var slots = places.Select(p => new RowSlot(p.Pile.Top.Tapped && !compact, p.Layers)).ToArray();
            var box = at ?? BoxOf(region);
            // With no creatures, a land row also takes the empty creature row (larger lands, and
            // no ring of empty table).
            // Not across a half row or past a planeswalker in its spot: the lands would run over them (via-UI audit, #34).
            if (region == ShownLands && _shown.Creatures.Count == 0 && _shown.Others.Count == 0 && _shown.Attackables.Count == 0) box = Union(box, BoxOf(ShownFront));
            if (region == YourLands && view.You.Creatures.Count == 0 && view.You.Others.Count == 0 && view.You.Attackables.Count == 0) box = Union(box, BoxOf(YourFront));
            // Keep the creature rows' tags ("Came in this turn" hangs under a creature) clear of
            // the land rows, which grow to fill their height.
            // With a half row between them, the tags hang into the half row's top margin instead and the
            // land row keeps its whole height (#34: lands must not shrink first).
            if (region == YourLands && view.You.Others.Count == 0) box = box with { Y = box.Y + Tokens.LandRowGap, Height = Math.Max(0, box.Height - Tokens.LandRowGap) };
            if (region == ShownLands && _shown.Others.Count == 0) box = box with { Height = Math.Max(0, box.Height - Tokens.LandRowGap / 2) };
            // A land pile's count hangs over its top edge: keep it off the half row's tiles and the
            // creature row's tags (badge-apart, #38).
            // A pile count under a tagged creature ("Blocking") needs a little more (badge-apart, #41).
            var pileClear = Tokens.PileCountClear + (yourTagged ? Tokens.PileTagClear : 0);
            if (region == YourLands && piles.Any(p => p.Label.Length > 0)) box = box with { Y = box.Y + pileClear, Height = Math.Max(0, box.Height - pileClear) };
            // While a creature of yours shows a tag, the half row steps down by the tag's height so the
            // tag never covers a tile's name (#41); otherwise only the plaque hangs into it.
            var tagGap = yourTagged ? Tokens.CompactTagClear : Tokens.CompactTagGap;
            if (region == YourOthers) box = box with { Y = box.Y + tagGap, Height = Math.Max(0, box.Height - tagGap) };
            RowArrangement Arrange(Box region, int variant) => ArrangeRow(zBase, variant, new RowShape(region, size, gap, align), slots);
            var row = Arrange(box, 0);
            if (region == ShownLands && ShownHand != null)
            {
                // The hidden hand hangs over the top right: the row either stops before it, or
                // runs the full width below it. Take whichever gives the larger cards. When the
                // lands would overlap (their names hidden), the backs first close up (#34).
                var origin = GetGlobalRect().Position.X;
                (Box, RowArrangement)? Best(bool tight)
                {
                    ShownHand.Tight = tight;
                    if (ShownLandsLimit?.Invoke() is not float limit) return null;
                    var right = limit - origin - Tokens.HiddenHandGap;
                    var beside = right < box.Right ? box with { Width = Math.Max(0, right - box.X) } : box;
                    var drop = HiddenHandRow.Peek + Tokens.HiddenHandGap / 2;
                    var below = box with { Y = box.Y + drop, Height = Math.Max(0, box.Height - drop) };
                    var a = Arrange(beside, tight ? 3 : 1);
                    var b = Arrange(below, tight ? 4 : 2);
                    return Shown(b, size.X) > Shown(a, size.X) + 0.01f ? (below, b) : (beside, a);
                }
                var loose = Best(false);
                if (loose is { } l && l.Item2.Overlapping && Best(true) is { } t && Shown(t.Item2, size.X) > Shown(l.Item2, size.X) + 0.01f)
                    (box, row) = t;
                else
                {
                    ShownHand.Tight = false;
                    if (loose is { } chosen) (box, row) = chosen;
                }
            }
            // A region with no size yet (a half row the container has not laid out): the
            // region's ItemRectChanged lays the board out again once it has one.
            if (row.Slots.Count < places.Count) return;
            for (var i = 0; i < places.Count; i++)
            {
                if (places[i].Empty) continue;
                var slot = row.Slots[i];
                var pile = places[i].Pile;
                for (var m = 0; m < pile.Count; m++)
                {
                    var rect = m == 0 ? slot.Top : slot.Behind ?? slot.Top;
                    if (region == YourFront || region == ShownFront)
                        rect = AttackStep.Apply(rect, CombatCopy.MarksAttacker(_overlay.Tag(pile.Members[m], BoardZone.Battlefield).Text),
                            region == YourFront, Tokens.AttackStep);
                    // A row too long even at the minimum scale overlaps evenly (RowLayout): one group.
                    _pileOf[pile.Members[m].InstanceId] = row.Overlapping ? $"row:{zBase}" : pile.Count > 1 ? $"pile:{pile.Top.InstanceId}" : null;
                    _regionOf[pile.Members[m].InstanceId] = box;
                    wants.Add(new Want(pile.Members[m].InstanceId, pile.Members[m], null, BoardZone.Battlefield,
                        new Placement(rect, slot.RotationDegrees, 0), zBase + i * 4 + (m == 0 ? 2 : 1), m <= 1, m == 0 ? pile.Label : null, compact));
                }
            }
        }

        // The shown player's revealed hand cards (CR 701.20), face up in their place in the hidden-hand
        // row, only the bottom showing (named on a bottom tab), for exactly as long as the state says.
        if (ShownHand != null && ShownHand.IsVisibleInTree())
        {
            var row = BoxOf(ShownHand);
            var r = HiddenHandRow.Arrange(_shown.HandRevealed, row.Width, ShownHand.Tight);
            for (var i = 0; i < r.Backs.Count; i++)
            {
                if (!r.Revealed[i]) continue;
                var card = _shown.Hand[r.Indices[i]];
                var b = r.Backs[i];
                var rect = new Box(row.X + b.X, row.Y + b.Y, b.Width, b.Height);
                _regionOf[card.InstanceId] = rect;
                wants.Add(new Want(card.InstanceId, card, null, BoardZone.ShownHand, new Placement(rect, 0, 0), 500 + i, true, null));
            }
        }

        // Lands take the largest size their row fits, up to creature size, centred on the table.
        Row(_shown.Lands, ShownLands, Tokens.CardBattlefield, 18, RowAlign.Centre, 1000);
        if (ShownOthers != null) Row(_shown.Others, ShownOthers, Tokens.CardCompact, 12, RowAlign.Centre, 1500);
        // The front rank: planeswalkers and battles (things that can be attacked, CR 506.3) in their
        // own spot at the end by the life plates (left), a clear gap, then the creatures.
        void Front(PlayerView p, Control region, int zBase)
        {
            var walkers = p.Attackables;
            if (walkers.Count == 0)
            {
                Row(p.Creatures, region, Tokens.CardBattlefield, 18, RowAlign.Centre, zBase);
                return;
            }
            var box = BoxOf(region);
            var want = walkers.Count * (Tokens.CardBattlefield.X + 18) - 18;
            var w = Math.Min(want, box.Width * (p.Creatures.Count == 0 ? 1 : Tokens.AttackableShare));
            Row(walkers, region, Tokens.CardBattlefield, 18, RowAlign.Start, zBase + 600, box with { Width = w });
            var x = box.X + w + Tokens.AttackableGap;
            Row(p.Creatures, region, Tokens.CardBattlefield, 18, RowAlign.Centre, zBase, box with { X = x, Width = Math.Max(0, box.Right - x) });
        }
        if (ShownOthers != null) Front(_shown, ShownFront, 2000);
        else Row(_shown.NonLands, ShownFront, Tokens.CardBattlefield, 18, RowAlign.Centre, 2000);
        if (YourOthers != null) Front(view.You, YourFront, 3000);
        else Row(view.You.NonLands, YourFront, Tokens.CardBattlefield, 18, RowAlign.Centre, 3000);
        if (YourOthers != null) Row(view.You.Others, YourOthers, Tokens.CardCompact, 12, RowAlign.Centre, 3500);
        Row(view.You.Lands, YourLands, Tokens.CardBattlefield, 18, RowAlign.Centre, 4000);

        // #187: each player's commander, face up in the command zone on their plate (CR 903.6).
        var commandZ = 4500;
        foreach (var player in view.Players)
        {
            if (CommandRegion?.Invoke(player.Id) is not { } region) continue;
            var cards = player.Command.Where(c => !c.IsHidden).ToList();
            var box = BoxOf(region);
            if (cards.Count == 0 || box.Width <= 0) continue;
            // A partner pair (CR 702.124) shares the room, side by side.
            // No taller than the room, or the card covers the tax line under it.
            var w = Math.Min(Math.Min(Tokens.PileCard.X, box.Width / cards.Count), (box.Height - 1) * Tokens.PileCard.X / Tokens.PileCard.Y);
            var h = w * Tokens.PileCard.Y / Tokens.PileCard.X;
            var x = box.X + (box.Width - w * cards.Count) / 2;
            for (var i = 0; i < cards.Count; i++)
            {
                _regionOf[cards[i].InstanceId] = box;
                wants.Add(new Want(cards[i].InstanceId, cards[i], null, BoardZone.Command,
                    new Placement(new Box(x + i * w, box.Y + 1, w, h), 0, 0), commandZ++, true, null));
            }
        }

        // Hand: playable cards sit higher; the hovered one is only ringed, so no card covers another.
        var hand = view.You.Hand.Where(c => !c.IsHidden).ToList();
        var lifted = hand.Select(c => c.Highlight is CardHighlight.Playable or CardHighlight.Selectable).ToList();
        // Picking cards in the hand (the cleanup discard): only the picked ones rise, so they read as pulled out.
        var picked = hand.Select(c => _overlay.Look(c, BoardZone.Hand, CardVisuals.Default(c, BoardZone.Hand, _prompt)).Glow == CardGlow.Chosen).ToList();
        var picking = PickHomes.PicksInHand(_prompt, view);
        if (picking || picked.Any(p => p)) lifted = picked;
        // The window's bottom edge, in board coordinates: the fan keeps the top of each card above it.
        var band = BoxOf(HandBand);
        var fan = ArrangeHand(band, GetViewportRect().Size.Y - GetGlobalRect().Position.Y, picking, lifted.ToArray());
        for (var i = 0; i < hand.Count; i++)
            _regionOf[hand[i].InstanceId] = new Box(band.X, band.Y - Tokens.CardHand.Y, band.Width, band.Height + 2 * Tokens.CardHand.Y);
        for (var i = 0; i < hand.Count; i++)
            wants.Add(new Want(hand[i].InstanceId, hand[i], null, BoardZone.Hand, fan[i], 6000 + fan[i].Z, true, null));
        // How much of each covered hand card's left edge stays in view (canonical pixels).
        var strips = new Dictionary<Guid, float>();
        var costCovered = new HashSet<Guid>();
        for (var i = 0; i + 1 < hand.Count; i++)
        {
            strips[hand[i].InstanceId] = (fan[i + 1].Rect.X - fan[i].Rect.X) / (fan[i].Rect.Width / CardNode.Canonical.X);
            if (HandTab.CostCovered(fan[i], fan[i + 1])) costCovered.Add(hand[i].InstanceId);
        }

        // The top of the stack sits beside the combat line (between the two front rows).
        var combatLine = (BoxOf(ShownFront).Bottom + BoxOf(YourFront).Y) / 2;
        // Room is kept at the column's top for the "On the stack" caption over the highest entry.
        var column = BoxOf(StackColumn);
        // Room for the caption above and the info line (two lines, under the tag pill) below, so
        // neither runs into the prompt's heading under the column (layout audit, text-apart).
        column = column with { Y = column.Y + Tokens.StackCaptionRoom, Height = column.Height - Tokens.StackCaptionRoom };
        var stack = ArrangeStack(view.Stack.Count, column, combatLine);
        StackTop = stack.Count > 0 ? stack[0].Rect : null;
        StackHighest = stack.Count > 0 ? stack.Min(p => p.Rect.Y) - Tokens.CardStack.Y * 0.04f : 0; // tilt allowance
        for (var i = 0; i < view.Stack.Count; i++)
            _regionOf[view.Stack[i].Id] = BoxOf(StackColumn);
        for (var i = 0; i < view.Stack.Count; i++)
            wants.Add(new Want(view.Stack[i].Id, null, view.Stack[i], BoardZone.Stack, stack[i], 5000 + stack[i].Z, true, null));

        Markers(wants);
        FollowTurnedUp(view, wants);
        Continue(wants);
        // A permanent spell resolving (CR 608.3): its stack node goes and its card enters as a new
        // node; the new node starts where the stack card was, so the card visibly moves down.
        var wantedKeys = wants.Select(w => w.Key).ToHashSet();
        // Several stack entries can share one source (CR 113.2c, 405): the first stands for the card.
        foreach (var flight in _inFlight)
            if (wantedKeys.Contains(flight.Key) || !CanKeepDepartureFace(flight, view)) flight.Retire();
        var resolving = StackSources.FirstBySource(
            _nodes.Values.Where(n => n.Zone == BoardZone.Stack && !n.Leaving && !wantedKeys.Contains(n.Key)
                && n.SourceCardId is Guid src && wants.Any(w => w.Key == src && w.Zone == BoardZone.Battlefield)),
            n => n.SourceCardId);
        var keep = new HashSet<Guid>();
        foreach (var w in wants)
        {
            keep.Add(w.Key);
            var fresh = !_nodes.TryGetValue(w.Key, out var node) || node.Leaving;
            if (fresh)
            {
                node = new CardNode { Key = w.Key };
                node.Clicked += (n, b) => { LastClicked = n.Key; CardClicked?.Invoke(n, b); };
                node.Hovered += OnHovered;
                _nodes[w.Key] = node;
                AddChild(node);
            }
            var zoneChanged = node!.Zone != w.Zone;
            if (!fresh) Trace(node, w);
            node.Card = w.Card;
            node.Pile = _pileOf.GetValueOrDefault(w.Key);
            node.Zone = w.Zone;
            node.CompactTile = w.Compact;
            node.Visible = w.Visible;
            Style(node, w);
            node.SetHovered(w.Zone == BoardZone.Hand && _hoverKey == w.Key);
            if (w.Zone == BoardZone.ShownHand)
                node.SetBottomStrip(_hoverKey != w.Key ? w.Card!.Name : null);
            else if (w.Compact)
                // A tapped compact tile stays upright, slightly dimmed, with the tap mark (#34, owner
                // decision): CardNode draws the mark from the card.
                node.SetBottomStrip(null);
            else if (w.Zone == BoardZone.Stack)
                // Every entry below the top shows only its bottom edge: name it there (two
                // firings of one trigger are two entries, each labelled and hoverable).
                node.SetBottomStrip(w.Item != null && view.Stack.Count > 1 && view.Stack[0].Id != w.Key && _hoverKey != w.Key
                    ? w.Item.Description : null);
            else
                node.SetStrip(w.Zone == BoardZone.Hand && strips.TryGetValue(w.Key, out var strip) ? strip : null, costCovered.Contains(w.Key));
            if (fresh)
            {
                var origin = w.Zone == BoardZone.Hand && pass != Pass.Snap ? DrawOrigin() : null;
                // A spell cast from a graveyard or exile (flashback, CR 702.34) starts at that pile,
                // as the last laid-out view had its card. Cast from hand it continues the hand node.
                if (w.Zone == BoardZone.Stack && pass != Pass.Snap && w.Item?.SourceCardId is Guid castFrom && _laidOut != null)
                    origin = Destination(castFrom, _laidOut);
                if (w.Zone == BoardZone.Battlefield && _phasingIn.Contains(w.Key))
                {
                    node.MoveTo(w.Place, false);
                    Debug.MotionTrace.Mark("phase-in", node, node.Face.Name);
                    node.FadeIn();
                }
                else if (origin is { } o)
                {
                    Debug.MotionTrace.Mark(w.Zone == BoardZone.Stack ? "cast" : "draw", node, w.Card?.Name ?? w.Item?.Description ?? "");
                    node.MoveTo(new Placement(new Box(o.X - w.Place.Rect.Width / 4, o.Y - w.Place.Rect.Height / 4,
                        w.Place.Rect.Width / 2, w.Place.Rect.Height / 2), 0, 0), false);
                    node.MoveTo(w.Place, true);
                }
                else if (pass != Pass.Snap && w.Zone == BoardZone.Battlefield && resolving.TryGetValue(w.Key, out var from)
                    && from.Target is { } was)
                {
                    node.MoveTo(was, false);
                    node.MoveTo(w.Place, true);
                    from.Visible = false; // the card itself carries on
                }
                else
                {
                    node.MoveTo(w.Place, false);
                    if (pass != Pass.Snap) node.FadeIn();
                }
            }
            else
            {
                node.MoveTo(w.Place, animate: pass != Pass.Snap, glide: pass == Pass.Glide && !zoneChanged);
            }
        }

        foreach (var (key, node) in _nodes.ToList())
        {
            if (keep.Contains(key)) continue;
            _nodes.Remove(key);
            if (_hoverKey == key) _hoverKey = null;
            if (node.Zone == BoardZone.Battlefield && _phasingOut.Contains(key) && view.PhasedOut(key) is { } ghost)
            {
                if (_switchedSeat || !node.IsVisibleInTree())
                {
                    node.Retire();
                    continue;
                }
                // Use the new viewer projection, even if the old node still owns a previously known face.
                node.Card = null;
                node.SetFace(ZoneFanCard.PhasedFace(ghost, Cards));
                node.SetLook(CardGlow.None, false);
                node.SetBadges(null, CardGlow.None, null);
                node.SetSourceMark(false);
                node.FocusMode = FocusModeEnum.None;
                node.Modulate = Tokens.PhasingGhost;
                Debug.MotionTrace.Mark("phase-out", node, ghost.DisplayName);
                node.LeaveTo(null);
                _inFlight.Add(node);
                _phasingFades.Add(node);
                node.TreeExiting += () =>
                {
                    _inFlight.Remove(node);
                    _phasingFades.Remove(node);
                };
                continue;
            }
            // Only the departing physical card belongs to the cue. Its stack abilities
            // and other cards leaving in the same reflow keep their own transitions.
            if (!node.Countered && (_cueDepartures.Contains(key) || node.SourceCardId is Guid moving
                && _cueDepartures.Contains(moving) && _laidOut?.Stack.Any(s => s.Id == key && s.Kind == "Spell") == true))
            {
                node.Retire();
                continue;
            }
            // An unowned move may still fly to a public pile. Drop its old paint
            // immediately if the new projection conceals or changes that face.
            if (_switchedSeat || !CanKeepDepartureFace(node, view))
            {
                node.Retire();
                continue;
            }
            // A stack node is keyed by stack id: it flies to wherever its card went (graveyard,
            // or exile for a flashback spell), as the snapshot (from CardMoved) has it.
            if (node.Zone == BoardZone.Stack)
            {
                // A permanent spell resolving: the stack node goes and its card enters (a new node).
                var entered = node.SourceCardId is Guid src && _nodes.TryGetValue(src, out var e) && e.Zone == BoardZone.Battlefield ? e : null;
                Debug.MotionTrace.Mark(entered != null ? "resolve" : "stack-leave", entered ?? node, node.Face.Name);
            }
            node.LeaveTo(Destination(key, view) ?? (node.SourceCardId is Guid card ? Destination(card, view) : null));
            if (node.Visible)
            {
                _inFlight.Add(node);
                node.TreeExiting += () => _inFlight.Remove(node);
            }
        }

        // Draw order = desired z (child order also decides which card gets the click).
        var order = wants.OrderBy(w => w.Z).Select(w => _nodes[w.Key]).ToList();
        for (var i = 0; i < order.Count; i++)
            if (order[i].GetIndex() != i) MoveChild(order[i], i);
        LinkFocus(wants.Select(w => _nodes[w.Key]));
        KeepFocusOnPile(focused, piled);
        _laidOut = view;
        LaidOut?.Invoke();
    }

    /// <summary>CR 708.8: a face-down permanent turned face up is the same permanent. The engine re-keys it in the
    /// snapshot (<see cref="MatchView.TurnedUp"/>). An event can arrive before that snapshot. Keep the
    /// original node until the new id actually appears on the battlefield.</summary>
    private void FollowTurnedUp(MatchView view, List<Want> wants)
    {
        foreach (var (alias, now) in view.TurnedUp)
        {
            if (!_nodes.TryGetValue(alias, out var node) || node.Zone != BoardZone.Battlefield || node.Leaving
                || _nodes.ContainsKey(now) || !wants.Any(w => w.Key == now && w.Zone == BoardZone.Battlefield)) continue;
            _nodes.Remove(alias);
            if (_hoverKey == alias) _hoverKey = now;
            node.Key = now;
            _nodes[now] = node;
        }
    }

    /// <summary>One continuous node from hand to stack and back (see <see cref="CastContinuity"/>):
    /// paired by the stack entry's <c>SourceCardId</c>, never by name. Visual only.</summary>
    private void Continue(List<Want> wants)
    {
        var wanted = wants.Select(w => w.Key).ToHashSet();
        var orphans = _nodes.Where(kv => !wanted.Contains(kv.Key) && !kv.Value.Leaving
                && kv.Value.Zone is BoardZone.Hand or BoardZone.Command or BoardZone.Stack)
            .Select(kv => new CastContinuity.Orphan(kv.Key, kv.Value.Zone is BoardZone.Hand or BoardZone.Command, kv.Value.WasBeingCast, kv.Value.SourceCardId))
            .ToList();
        if (orphans.Count == 0) return;
        bool New(Guid key) => !_nodes.TryGetValue(key, out var n) || n.Leaving;
        var pairs = CastContinuity.Pair(orphans,
            wants.Where(w => w.Item != null && New(w.Key)).Select(w => w.Item!),
            // A commander's cast starts from, and a taken-back one returns to, its command zone.
            wants.Where(w => w.Zone is BoardZone.Hand or BoardZone.Command && w.Card != null && New(w.Key)).Select(w => w.Key),
            _view!.ViewerId);
        foreach (var (to, fromKey) in pairs)
        {
            var from = _nodes[fromKey];
            _nodes.Remove(fromKey);
            if (_hoverKey == fromKey) _hoverKey = null;
            from.Key = to;
            _nodes[to] = from;
        }
    }

    private bool CanKeepDepartureFace(CardNode node, MatchView view)
    {
        if (_phasingFades.Contains(node))
            return view.PhasedOut(node.Key) is { } ghost && node.Face == ZoneFanCard.PhasedFace(ghost, Cards);
        // CR 111.7–8 and 704.5d: a departing token has no card to fly to the destination.
        if (node.Zone == BoardZone.Battlefield && node.Face.IsToken) return false;
        var id = node.SourceCardId ?? node.Key;
        var face = node.Face.Source ?? node.Face;
        if (face.IsHidden) return false;
        // An ability without a painted source carries its public stack description.
        if (node.Zone == BoardZone.Stack && node.Face.Source == null && node.Face.ImageName == null
            && node.SourceCardId == null) return true;
        return view.FindCard(id) is { IsHidden: false, IsFaceDown: false } card && card.Name == face.Name;
    }

    // Debug motion marks (MotionTrace): what this update starts for an existing node.
    private void Trace(CardNode node, Want w)
    {
        if (Debug.MotionTrace.Sink == null) return;
        var name = w.Card?.Name ?? w.Item?.Description ?? "";
        if (node.Zone is BoardZone.Hand or BoardZone.Command && w.Zone == BoardZone.Stack) Debug.MotionTrace.Mark("cast", node, name);
        else if (node.Zone == BoardZone.Stack && w.Zone == BoardZone.Battlefield) Debug.MotionTrace.Mark("resolve", node, name);
        if (node.Card is { Tapped: false } && w.Card is { Tapped: true }) Debug.MotionTrace.Mark("tap", node, name);
    }

    // Every piled permanent's pile, as last laid out.
    private Dictionary<Guid, LandGroup> _piles = new();

    /// <summary>Keys alone (#94): picking the focused top of a pile moves that card to the picked pile;
    /// the focus stays on the pile and goes to its next member, so Enter takes one after another.</summary>
    private void KeepFocusOnPile(CardNode? focused, IReadOnlyList<LandGroup> piles)
    {
        var before = _piles;
        _piles = piles.SelectMany(p => p.Members.Select(m => (m.InstanceId, p))).ToDictionary(x => x.InstanceId, x => x.p);
        if (focused == null || !before.TryGetValue(focused.Key, out var was)
            || !_piles.TryGetValue(focused.Key, out var now) || was.Chosen == now.Chosen) return;
        var next = was.Members.FirstOrDefault(m => m.InstanceId != focused.Key
            && _piles.TryGetValue(m.InstanceId, out var p) && p.Chosen == was.Chosen);
        if (next != null && NodeOf(next.InstanceId) is { } node) node.CallDeferred(Control.MethodName.GrabFocus);
    }

    /// <summary>The top card of the unpicked pile of permanents identical to <paramref name="id"/>: what
    /// a player clicks to take one more of them (the click-driven games). Null: not in a pile.</summary>
    public CardNode? NextOfPile(Guid id) =>
        _piles.TryGetValue(id, out var mine) && _piles.Values.FirstOrDefault(p => !p.Chosen && p.Key == mine.Key) is { } rest
            ? NodeOf(rest.Top.InstanceId)
            : null;

    /// <summary>The top cards of both halves (picked and not) of the pile <paramref name="id"/> is in.</summary>
    public IEnumerable<CardNode> PileHalves(Guid id) =>
        _piles.TryGetValue(id, out var mine)
            ? _piles.Values.Where(p => p.Key == mine.Key).Distinct().Select(p => NodeOf(p.Top.InstanceId)).OfType<CardNode>()
            : [];

    private void Style(CardNode node, Want w)
    {
        if (w.Item is { } item)
        {
            node.SetFace(CardFace.ForStackItem(item, Cards, item.SourceCardId is Guid source ? _view?.FindCard(source) : null));
            var fallback = new CardLook(item.IsSelectable ? CardGlow.Selectable : CardGlow.Attacking, false);
            var look = _overlay.StackLook(item, fallback);
            node.SetRefused(false);
            node.SetLook(look.Glow, look.Dim, look.Slight);
            node.SetCasting(item.IsBeingCast);
            node.WasBeingCast = item.IsBeingCast;
            node.SourceCardId = item.SourceCardId;
            node.SetBadges(item.IsBeingCast ? "Casting…" : null, CardGlow.Attacking, null);
            return;
        }
        var card = w.Card!;
        node.SetCasting(false);
        node.WasBeingCast = false;
        node.SourceCardId = null;
        var face = CardFace.From(card, Cards);
        // A permanent is not a card to cast or play: the engine's refusal (#52) says nothing about it.
        if (w.Zone == BoardZone.Battlefield) face = face with { NotPlayable = null };
        if (w.Zone == BoardZone.Command && _view?.HolderOf(card.InstanceId) is { } holder)
            face = face with { Counters = null, CommandNote = CommanderReadout.Note(holder, card.InstanceId, CommanderReadout.OfferedCost(holder, _prompt, card.InstanceId)) };
        // In hand a card has no counters; a planeswalker's printed loyalty is on the card itself.
        node.SetFace(w.Zone is BoardZone.Hand or BoardZone.ShownHand ? face with { Counters = null } : face);
        var l = _overlay.Look(card, w.Zone, CardVisuals.Default(card, w.Zone, _prompt));
        node.SetRefused(l.Refused);
        node.SetLook(l.Glow, l.Dim, l.Slight);
        var (tag, colour) = TagOf(card, w.Zone);
        node.SetBadges(tag, colour, w.Pile, trimTag: tag != null && tag == card.ChosenCardName);
    }

    private void OnHovered(CardNode node, bool inside)
    {
        if (node.Leaving) return;
        if (inside)
        {
            HoverChanged?.Invoke(node);
            if (node.Zone == BoardZone.Hand && _hoverKey != node.Key)
            {
                Debug.MotionTrace.Mark("hover", node, node.Card?.Name ?? "");
                if (_hoverKey is Guid was) NodeOf(was)?.SetHovered(false);
                _hoverKey = node.Key;
                node.SetHovered(true);
                // One held card: a pointer moved onto a card takes the keys' focus with it, so Enter
                // acts on the card ringed and previewed. A hand moving by itself takes no focus.
                if (!_handMovedHover && node.FocusMode == FocusModeEnum.All && !node.HasFocus()
                    && GetViewport().GuiGetFocusOwner() is CardNode { Zone: BoardZone.Hand })
                    node.GrabFocus();
            }
        }
        else
        {
            HoverChanged?.Invoke(null);
            if (_hoverKey == node.Key)
            {
                _hoverKey = null;
                node.SetHovered(false);
            }
        }
    }
}
