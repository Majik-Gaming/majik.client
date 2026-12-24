using System.Text;
using Majik.Client.Ui.Layout;

namespace Majik.Client.Ui.Scenario;

/// <summary>What kind of on-screen thing a <see cref="ScreenNode"/> is.</summary>
public enum ScreenNodeKind { Card, Button, Plate, Row }

/// <summary>
/// One thing a player could see and act on, as the scenario host reports it (UI scenario tests).
/// <see cref="Handle"/> is the host's own reference for the node during one query.
/// </summary>
public sealed record ScreenNode(int Handle, ScreenNodeKind Kind, string Name)
{
    /// <summary>Instance id (cards; stack id on the stack).</summary>
    public Guid? Id { get; init; }

    /// <summary>"hand", "battlefield", "stack", "modal", "command" or "fan" (cards).</summary>
    public string? Zone { get; init; }

    /// <summary>"you" or "opponent" (cards on the battlefield, plates).</summary>
    public string? Owner { get; init; }

    /// <summary>"primary" or "cancel" (buttons).</summary>
    public string? Role { get; init; }

    /// <summary>A modal row's answer tag ("mode:2", "ability:..."), when it has one.</summary>
    public string? Tag { get; init; }

    public Box Rect { get; init; }
    public bool Visible { get; init; }
    public bool Enabled { get; init; } = true;
    public string Glow { get; init; } = "None";
    public string GlowColour { get; init; } = "";
    public bool Dim { get; init; }
    public bool Focused { get; init; }
    public bool Tapped { get; init; }
    /// <summary>A pile's count as drawn ("×4", "3 of 7").</summary>
    public string Pile { get; init; } = "";
    public string Path { get; init; } = "";
}

/// <summary>Raised when a selector matches nothing; the message lists what is on screen.</summary>
public sealed class SelectorException(string message) : Exception(message);

/// <summary>
/// How a UI scenario names what to act on. Set one family: a card by <see cref="Name"/> (with
/// <see cref="Index"/> counting left to right), by <see cref="Id"/>, or by <see cref="Zone"/> +
/// <see cref="Position"/>; a button by <see cref="Button"/> label or <see cref="Role"/>; a player
/// by <see cref="Plate"/>; a modal row by <see cref="Tag"/>. <see cref="Zone"/> and
/// <see cref="Owner"/> narrow a card selector.
/// </summary>
public sealed record Selector
{
    public string? Name { get; init; }
    public int Index { get; init; }
    public Guid? Id { get; init; }
    public string? Zone { get; init; }
    public string? Owner { get; init; }
    public int? Position { get; init; }
    public string? Button { get; init; }
    public string? Role { get; init; }
    public string? Plate { get; init; }
    public string? Tag { get; init; }

    public override string ToString()
    {
        if (Button != null) return $"button \"{Button}\"";
        if (Role != null) return $"the {Role} button";
        if (Plate != null) return $"the {Plate} player plate";
        if (Tag != null) return $"row \"{Tag}\"";
        var b = new StringBuilder();
        if (Id is { } id) b.Append($"card {id.ToString()[..8]}");
        else if (Name != null) b.Append($"card \"{Name}\"").Append(Index > 0 ? $" #{Index}" : "");
        else b.Append($"card at position {Position ?? 0}");
        if (Owner != null) b.Append($" of {Owner}");
        if (Zone != null) b.Append($" in {Zone}");
        return b.ToString();
    }
}

/// <summary>Finds the one node a <see cref="Selector"/> means.</summary>
public static class SelectorResolver
{
    private static readonly string[] ZoneOrder = ["hand", "battlefield", "stack", "modal", "command"];

    public static ScreenNode Resolve(Selector selector, IReadOnlyList<ScreenNode> nodes)
    {
        ArgumentNullException.ThrowIfNull(selector);
        ArgumentNullException.ThrowIfNull(nodes);
        var visible = nodes.Where(n => n.Visible).ToList();
        var matches = Matches(selector, visible);
        var index = selector.Position ?? selector.Index;
        if (matches.Count > index) return matches[index];
        var why = matches.Count == 0 ? "nothing matches" : $"only {matches.Count} match";
        throw new SelectorException($"{selector}: {why}. On screen: {Describe(visible)}");
    }

    public static List<ScreenNode> Matches(Selector s, IEnumerable<ScreenNode> nodes)
    {
        bool Eq(string? a, string? b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
        IEnumerable<ScreenNode> q;
        if (s.Button != null)
            q = nodes.Where(n => n.Kind == ScreenNodeKind.Button && (Eq(n.Name, s.Button) || Eq(Label(n.Name), s.Button))
                && (s.Owner == null || Eq(n.Owner, s.Owner)));
        else if (s.Role != null) q = nodes.Where(n => n.Kind == ScreenNodeKind.Button && Eq(n.Role, s.Role));
        else if (s.Plate != null) q = nodes.Where(n => n.Kind == ScreenNodeKind.Plate && Eq(n.Owner, s.Plate));
        else if (s.Tag != null) q = nodes.Where(n => n.Kind == ScreenNodeKind.Row && Eq(n.Tag, s.Tag));
        else
        {
            q = nodes.Where(n => n.Kind == ScreenNodeKind.Card);
            if (s.Id is { } id) q = q.Where(n => n.Id == id);
            if (s.Name != null) q = q.Where(n => Eq(n.Name, s.Name));
            if (s.Zone != null) q = q.Where(n => Eq(n.Zone, s.Zone));
            if (s.Owner != null) q = q.Where(n => Eq(n.Owner, s.Owner));
        }
        return q.OrderBy(n => ZoneRank(n.Zone)).ThenBy(n => n.Rect.X).ThenBy(n => n.Rect.Y).ToList();
    }

    /// <summary>A button's label without its key hint ("Pay automatically  ·  Space" → "Pay automatically").</summary>
    public static string Label(string text) => text.Split('·')[0].Trim();

    private static int ZoneRank(string? zone) => zone == null ? 0 : Array.IndexOf(ZoneOrder, zone.ToLowerInvariant()) is var i and >= 0 ? i : ZoneOrder.Length;

    /// <summary>A one-line inventory of the visible nodes, grouped (for failure messages).</summary>
    public static string Describe(IEnumerable<ScreenNode> nodes)
    {
        var list = nodes.Where(n => n.Visible).ToList();
        var parts = new List<string>();
        foreach (var g in list.Where(n => n.Kind == ScreenNodeKind.Card).GroupBy(n => (n.Zone, n.Owner)).OrderBy(g => ZoneRank(g.Key.Zone)))
            parts.Add($"{g.Key.Zone}{(g.Key.Owner is { } o && g.Key.Zone == "battlefield" ? $" ({o})" : "")}: "
                + string.Join(", ", g.OrderBy(n => n.Rect.X).Select(n => n.Name + (n.Glow != "None" ? $" <{n.Glow}>" : ""))));
        var buttons = list.Where(n => n.Kind == ScreenNodeKind.Button).Select(n => $"[{n.Name}]{(n.Enabled ? "" : " (disabled)")}").ToList();
        if (buttons.Count > 0) parts.Add("buttons: " + string.Join(" ", buttons));
        var rows = list.Where(n => n.Kind == ScreenNodeKind.Row).Select(n => $"{n.Tag}").ToList();
        if (rows.Count > 0) parts.Add("rows: " + string.Join(", ", rows));
        var plates = list.Where(n => n.Kind == ScreenNodeKind.Plate).Select(n => n.Owner).ToList();
        if (plates.Count > 0) parts.Add("plates: " + string.Join(", ", plates));
        return parts.Count == 0 ? "(nothing)" : string.Join("; ", parts);
    }
}
