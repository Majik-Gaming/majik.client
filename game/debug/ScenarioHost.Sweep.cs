#if DEBUG
using System.Text.Json.Nodes;
using Godot;
using Majik.Client.Game.Table;
using Majik.Client.Game.Theme;
using Majik.Client.Game.Ui.Builder;
using Majik.Client.Presentation.Cards;
using Majik.Client.Session.Decks;
using Majik.Client.Ui.Board;
using Majik.Client.Ui.Layout;
using MatchScreen = Majik.Client.Game.Scenes.Match;

namespace Majik.Client.Game.Debug;

/// <summary>
/// The preview sweep: every card of a set through the real previews (the floating one of the table
/// and the dialogs, the zone fan's, the deck builder's) and the scaled table and fan cards, one card a frame.
/// A preview that asks to be laid out again more than <see cref="SweepLimit"/> times for one card is
/// not settling: it is hidden, which ends the loop, and reported. A loop this count cannot see never
/// replies; the last <c>[sweep]</c> line printed names the card.
/// </summary>
public partial class ScenarioHost
{
    // A settling preview changes its frame a handful of times (at most 4 measured).
    private const int SweepLimit = 20;

    // Canonical pixels; a preview's name is 13 and shrinks from there.
    private const int ReadableName = 9;

    // The deck builder's header row and top and bottom margins, above and below its columns.
    private const int BuilderHeader = 90;

    private sealed class Sweep
    {
        public required IReadOnlyList<CardFace> Cards { get; init; }
        public required PreviewPanel Panel { get; init; }
        public required CardSide Builder { get; init; }
        public required Control Anchor { get; init; }
        public required List<(string Surface, CardNode Node, bool Preview)> Surfaces { get; init; }
        public Dictionary<string, int> Changes { get; } = [];
        public CardFace? Showing { get; set; }
        public int Index { get; set; }
        public int Most { get; set; }
        public JsonArray Unsettled { get; set; } = [];
        public JsonArray Cut { get; set; } = [];
    }

    private Sweep? _sweep;

    /// <summary><c>set</c> ("all" or "shapes") starts a sweep on a match with a zone fan open;
    /// <c>count</c> shows that many more cards and reports what they found.</summary>
    private JsonObject? SweepCards(Op op)
    {
        if (op.Stage == 0)
        {
            if (Match is not { Fan: { } } match) return Fail("the sweep needs a match with a zone fan open");
            if ((string?)op.Req["set"] is { } set)
            {
                var browser = CardBrowser.Shared;
                if (!browser.IsCompleted) return null;
                _sweep?.Builder.QueueFree();
                _sweep = StartSweep(match, set, browser.Result);
            }
            if (_sweep == null) return Fail("no sweep: give a set");
            op.Point = _sweep.Index + ((int?)op.Req["count"] ?? 0);
            op.Stage = 1;
        }
        var sweep = _sweep!;
        // The frame before showed this card, and its deferred calls have run.
        if (sweep.Showing is { } shown) Measure(sweep, shown);
        sweep.Showing = null;
        if (sweep.Index < Math.Min(op.Point, sweep.Cards.Count))
        {
            Show(sweep, Match!.Fan!, sweep.Cards[sweep.Index++]);
            return null;
        }
        var reply = new JsonObject
        {
            ["total"] = sweep.Cards.Count, ["done"] = sweep.Index, ["most"] = sweep.Most,
            ["unsettled"] = sweep.Unsettled, ["cut"] = sweep.Cut,
        };
        sweep.Unsettled = [];
        sweep.Cut = [];
        return Ok(reply);
    }

    private Sweep StartSweep(MatchScreen match, string set, CardBrowser browser)
    {
        Paints.Unpainted = true;
        IReadOnlyList<CardFace> pool = browser.Search(new CardQuery()).Select(n => CardFace.FromName(n, CardInfoService.Shared)).ToList();
        var anchor = new Control { Position = new Vector2(Size().X * 0.3f, Size().Y * 0.6f), Size = Tokens.CardHand, MouseFilter = Control.MouseFilterEnum.Ignore };
        match.AddChild(anchor);
        var builder = new CardSide(() => { });
        match.AddChild(builder);
        // As tall as the deck builder gives its card column (the window less its header and margins),
        // set once in the tree so the column sizes its card.
        builder.Position = new Vector2(Size().X - Tokens.BuilderSideWidth, 0);
        builder.Size = new Vector2(Tokens.BuilderSideWidth, Size().Y - BuilderHeader);
        var surfaces = new List<(string, CardNode, bool)>
        {
            ("floating preview", (CardNode)((PreviewPanel)match.PreviewLayer).Card, true),
            ("fan preview", (CardNode)match.Fan!.PreviewCard, true),
            ("deck builder preview", builder.Card, true),
        };
        // The table's cards at the sizes it draws them: the hand, a small permanent, the stack, a choice tile.
        foreach (var (name, zone, width) in new[]
        {
            ("hand card", BoardZone.Hand, Tokens.CardHand.X), ("small permanent", BoardZone.Battlefield, 72f),
            ("stack card", BoardZone.Stack, 110f), ("fan card", BoardZone.Fan, 130f), ("choice tile", BoardZone.Modal, CardNode.Canonical.X),
        })
        {
            var node = new CardNode { Zone = zone, KeyboardFocusable = false, MouseFilter = Control.MouseFilterEnum.Ignore };
            match.AddChild(node);
            node.MoveTo(new Placement(new Box(surfaces.Count * 120, 0, width, width * CardNode.Canonical.Y / CardNode.Canonical.X), 0, 0), false);
            surfaces.Add((name, node, false));
        }
        var sweep = new Sweep
        {
            Cards = set == "all" ? pool : PreviewSweepSet.Choose(pool),
            Panel = (PreviewPanel)match.PreviewLayer, Builder = builder, Anchor = anchor, Surfaces = surfaces,
        };
        foreach (var (surface, node, preview) in surfaces)
        {
            if (!preview) continue;
            node.FrameHeightChanged += () =>
            {
                var changes = sweep.Changes[surface] = sweep.Changes.GetValueOrDefault(surface) + 1;
                sweep.Most = Math.Max(sweep.Most, changes);
                if (changes != SweepLimit + 1) return;
                node.Visible = false; // the owner no longer places a hidden preview
                sweep.Unsettled.Add((JsonNode)$"{sweep.Cards[sweep.Index - 1].Name} ({surface})");
            };
        }
        return sweep;
    }

    private Vector2 Size() => GetViewport().GetVisibleRect().Size;

    private static void Show(Sweep sweep, FanView fan, CardFace face)
    {
        // Printed before anything is drawn: a client that stops answering has this as its last line.
        GD.Print($"[sweep] {sweep.Index} {face.Name}{(face.IsToken ? " (token)" : "")}");
        sweep.Changes.Clear();
        sweep.Showing = face;
        sweep.Panel.Show(face, sweep.Anchor);
        fan.DebugPreview(face);
        sweep.Builder.ShowFace(face);
        foreach (var (_, node, preview) in sweep.Surfaces)
            if (!preview) node.SetFace(face);
    }

    private static void Measure(Sweep sweep, CardFace face)
    {
        foreach (var (surface, node, preview) in sweep.Surfaces)
        {
            // Hidden above, or given no room.
            if (!node.Visible) continue;
            var (name, rules) = node.CutText();
            if (name) sweep.Cut.Add((JsonNode)$"name\t{surface}\t{face.Name}");
            // Shrunk past reading, drawn whole or not (project item 355036799).
            else if (preview && node.NameFontSize < ReadableName) sweep.Cut.Add((JsonNode)$"small name\t{surface}\t{face.Name}");
            // A table card cuts its rules text by design; the preview shows all of it.
            if (preview && rules) sweep.Cut.Add((JsonNode)$"rules\t{surface}\t{face.Name}");
        }
    }
}
#endif
