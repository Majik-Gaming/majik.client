using Majik.Core.Api.Dtos;

namespace Majik.Client.Presentation.Match;

/// <summary>CR 702.26d: phasing changes status on the battlefield.</summary>
public static class PhasingEvents
{
    public const string Out = "PermanentPhasedOutEvent";
    public const string In = "PermanentPhasedInEvent";

    public static IReadOnlyList<Guid> Ids(EventDto e) =>
        GameLog.Items(e.Payload, "permanentIds")
            .Select(item => item.ValueKind == System.Text.Json.JsonValueKind.String && item.TryGetGuid(out var id) ? id : Guid.Empty)
            .ToList();

    internal static string LogLine(EventDto e, MatchView before, MatchView after)
    {
        var ids = Ids(e);
        var going = e.Type == Out;
        var verb = going ? "out" : "in";
        if (ids.Count == 0) return $"A permanent phases {verb}";

        // Every id counts for the common owner: "Your A, B, C and 5 more" must not take in another seat's.
        var subjects = ids.Select(id => Subject(id, before, after, going)).ToList();
        var commonSeat = subjects[0].Seat;
        var sameSeat = commonSeat != null && subjects.All(s => s.Seat == commonSeat);
        string Word((Guid? Seat, string Name) subject) => sameSeat || subject.Seat is not Guid seat ? subject.Name
            : $"{Possessive(after, seat)} {subject.Name}";
        var words = subjects.Take(3).Select(Word)
            .Select((word, i) => i > 0 && word.StartsWith("Your ", StringComparison.Ordinal) ? "y" + word[1..] : word).ToList();
        if (ids.Count > words.Count) words.Add($"{ids.Count - words.Count} more");
        var text = words.Count == 1 ? words[0] : $"{string.Join(", ", words.Take(words.Count - 1))} and {words[^1]}";
        if (sameSeat) text = $"{Possessive(after, commonSeat!.Value)} {text}";
        return $"{text} {(ids.Count == 1 ? "phases" : "phase")} {verb}";
    }

    private static string Possessive(MatchView view, Guid seat) => seat == view.ViewerId ? "Your"
        : view.Player(seat) is { } player ? $"{player.ShortName}'s" : "Another player's";

    private static (Guid? Seat, string Name) Subject(Guid id, MatchView before, MatchView after, bool going)
    {
        if (id == Guid.Empty) return (null, "A permanent");

        // The snapshot at the first event of an untap may reflect both halves of the turn-based action.
        var away = going ? after : before;
        foreach (var seat in away.Players)
            if (seat.PhasedOut.FirstOrDefault(card => card.Id == id) is { } phased)
                return (phased.NameIsConcealed ? null : seat.Id, phased.DisplayName);

        var live = going ? before : after;
        foreach (var seat in live.Players)
            if (seat.Battlefield.FirstOrDefault(card => card.InstanceId == id) is { } card)
            {
                var name = card.IsFaceDown ? card.FaceDownCard?.Name : card.Name;
                return name == null ? (null, "A face-down permanent")
                    : (seat.Id, new PhasedPermanentView(id, name, card.IsFaceDown, seat.Id, false, null, card.IsToken).DisplayName);
            }

        return (null, "A permanent");
    }
}
