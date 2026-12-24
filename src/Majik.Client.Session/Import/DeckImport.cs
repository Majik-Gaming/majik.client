using Majik.Client.Session.Decks;
using Majik.Core.Api;
using Majik.Core.CardData;
using Majik.Core.Rules;
using Majik.Core.ValueObjects;

namespace Majik.Client.Session;

/// <summary>A card of an imported list that a game refuses.</summary>
/// <param name="Copies">Its copies in the main deck and the sideboard together.</param>
/// <param name="Why">The engine's plain words (<c>CardRefusal.Summary</c>).</param>
public sealed record RefusedImportCard(string Name, int Copies, string Why);

/// <summary>A card of a list that is, or may be marked as, its commander (CR 903.3).</summary>
/// <param name="Colours">Its colour identity (CR 903.4) as letters in WUBRG order; empty when
/// colourless. The engine's card data.</param>
public sealed record CommanderCard(string Name, string Colours);

/// <summary>
/// A deck list a game can be dealt. Only <see cref="DeckImport.Check"/> makes one, and only for a
/// list nothing refuses: a card a game refuses must never enter a game, because one put onto the
/// battlefield by an effect is not checked again (engine #4945).
/// </summary>
public sealed class PlayableDeck
{
    internal PlayableDeck(string name, IReadOnlyList<string> main, IReadOnlyList<string> sideboard,
        IReadOnlyList<string> commanders, int seats) =>
        (Name, Main, Sideboard, Commanders, Seats) = (name, main, sideboard, commanders, seats);

    /// <summary>The number of seats the engine's check was asked for (#4817: a card may be proved
    /// for two seats and not for more). A game of more seats does not take the deck.</summary>
    public int Seats { get; }

    /// <summary>The list's own name, else "Imported deck".</summary>
    public string Name { get; }

    /// <summary>Card names of the main deck, one entry per copy, as the card pool names them.</summary>
    public IReadOnlyList<string> Main { get; }

    /// <summary>Card names of the sideboard, one entry per copy.</summary>
    public IReadOnlyList<string> Sideboard { get; }

    /// <summary>The marked commander or pair, each also in <see cref="Main"/> (CR 903.5a); empty in
    /// a format with none.</summary>
    public IReadOnlyList<string> Commanders { get; }
}

/// <summary>What a pasted list holds and everything that keeps it from being played.</summary>
/// <param name="Main">The main deck, one line a card, under the pool's names (an unknown card
/// under the name written).</param>
/// <param name="Unreadable">Lines of the text that were not understood.</param>
/// <param name="Unknown">Cards no card in the pool is called.</param>
/// <param name="Problems">The engine's deck and format check, in its words; one about a card
/// names it.</param>
/// <param name="Refused">The cards a game refuses, most copies first.</param>
/// <param name="Notes">What was left out or moved while reading; none of it blocks the deck.</param>
/// <param name="Deck">The deck to deal; null when anything above (but a note) stands.</param>
public sealed record DeckImportResult(IReadOnlyList<DeckListLine> Main, IReadOnlyList<DeckListLine> Sideboard,
    IReadOnlyList<string> Unreadable, IReadOnlyList<DeckListLine> Unknown, IReadOnlyList<string> Problems,
    IReadOnlyList<RefusedImportCard> Refused, IReadOnlyList<string> Notes, PlayableDeck? Deck)
{
    /// <summary>The format the list was checked in: the deck's own.</summary>
    public MatchFormat Format { get; init; } = MatchFormat.Modern;

    /// <summary>The list's own name, else "Imported deck".</summary>
    public string Name { get; init; } = DeckImport.DefaultName;

    /// <summary>The text that was checked, so the commander can be marked again.</summary>
    public string Text { get; init; } = "";

    /// <summary>The marked commander, or the pair, in the order marked.</summary>
    public IReadOnlyList<CommanderCard> Commanders { get; init; } = [];

    /// <summary>The legendary cards of the list, any of which may be marked; the marked first.
    /// Empty in a format with no commander. Which of them may be one is the engine's check.</summary>
    public IReadOnlyList<CommanderCard> Candidates { get; init; } = [];

    /// <summary>CR 903.4, 702.124c — the colour identity of the commander, or of the pair together.</summary>
    public string CommanderColours =>
        new("WUBRG".Where(c => Commanders.Any(k => k.Colours.Contains(c, StringComparison.Ordinal))).ToArray());

    /// <summary>Everything that makes the list illegal in its format: <see cref="Problems"/> and
    /// the cards nobody knows, in the engine's words.</summary>
    public IReadOnlyList<string> Illegalities => Problems.Concat(Unknown.Select(u => $"unknown card: {u.Name}")).ToList();

    /// <summary>The list can be held as your deck. One with a commander is kept as it is, legal or
    /// not, so that the commander can be marked and the reasons read (#186; no game starts with
    /// it yet); any other only when a game can be dealt it.</summary>
    public bool CanKeep => Deck != null || (Format.HasCommander && Unreadable.Count == 0 && Main.Count > 0);

    /// <summary>The cards of the text that are no part of the deck (maybeboard, tokens).</summary>
    public IReadOnlyList<DeckListLine> LeftOut { get; init; } = [];

    /// <summary>The list can be opened in the deck builder: at least one card was read, whatever
    /// is said against it.</summary>
    public bool CanOpen => Main.Count + Sideboard.Count > 0;

    /// <summary>The list as a new deck of the deck builder, which makes Commander decks: what was
    /// read, refused and unknown cards included, and nothing judged.</summary>
    public SavedDeck ToSavedDeck() => new("", Name, MatchFormat.Commander.Id,
        Commanders.Select(c => c.Name).ToList(), Main.ToList(), Sideboard.ToList());

    public int MainCount => Main.Sum(l => l.Count);
    public int SideboardCount => Sideboard.Sum(l => l.Count);
}

/// <summary>
/// Import of a pasted deck list (#185, #186). The client reads the text and looks the names up; the
/// verdict is the engine's own: <see cref="DeckCheck.Problems"/> (deck rules, format legality,
/// the commander and its colour identity, cards it cannot play) and, for the plain words,
/// <see cref="DeckSupport.Unsupported"/>.
/// </summary>
public static class DeckImport
{
    /// <summary>The name of an imported deck whose list gives none.</summary>
    public const string DefaultName = "Imported deck";

    internal const int MaxNameLength = 40;

    /// <summary>The card pool's name for <paramref name="written"/> (a reprint's name, a front
    /// face), or the name as written when no card has it.</summary>
    public static string PoolName(string written) => CardNames.Resolve(written) ?? written;

    /// <summary>Read and check <paramref name="text"/>. Safe to call off the main thread; the first
    /// call reads the card pool.</summary>
    /// <param name="format">The format chosen, Modern when null. A list with a commander section is
    /// a Commander deck whatever was chosen.</param>
    /// <param name="commanders">The cards the player marked; null takes the list's own.</param>
    /// <param name="seats">The seats of the game the deck is for (<c>DeckCheck.Problems</c>).</param>
    public static DeckImportResult Check(string text, MatchFormat? format = null, IReadOnlyList<string>? commanders = null,
        int seats = 2) =>
        Check(text, format, commanders, seats, EngineChecks.Real);

    internal static DeckImportResult Check(string text, MatchFormat? format, IReadOnlyList<string>? commanders, int seats,
        EngineChecks engine) =>
        Judge(DeckListParser.Parse(text), format, commanders, seats, pasted: true, engine) with { Text = text };

    /// <summary>A list that was not typed (a downloaded precon deck), checked as it stands: nothing
    /// is guessed, moved from the sideboard or marked beyond what it says.</summary>
    /// <param name="list">The list; its commanders are among its main deck (CR 903.5a).</param>
    /// <param name="format">The format of the game it is for.</param>
    /// <param name="seats">The seats of that game.</param>
    public static DeckImportResult Check(ParsedDeckList list, MatchFormat format, int seats)
    {
        ArgumentNullException.ThrowIfNull(list);
        ArgumentNullException.ThrowIfNull(format);
        return Judge(list, format, null, seats, pasted: false, EngineChecks.Real);
    }

    /// <summary>A saved deck, checked again by the same check: the engine may refuse today what it
    /// took when the deck was saved.</summary>
    /// <param name="format">The format of the game it is for.</param>
    /// <param name="seats">The seats of that game.</param>
    /// <param name="commanders">Commanders marked anew; null takes the deck's.</param>
    public static DeckImportResult Check(SavedDeck deck, MatchFormat format, int seats, IReadOnlyList<string>? commanders = null) =>
        Check(deck, format, seats, commanders, EngineChecks.Real);

    internal static DeckImportResult Check(SavedDeck deck, MatchFormat format, int seats, IReadOnlyList<string>? commanders,
        EngineChecks engine)
    {
        ArgumentNullException.ThrowIfNull(deck);
        var saved = new ParsedDeckList(deck.Name, deck.Main, deck.Sideboard, [], [], deck.Commanders.Count > 0)
        {
            Commanders = deck.Commanders,
        };
        // Judged as stored: nothing is guessed, moved or marked for a saved deck.
        return Judge(saved, format, commanders ?? deck.Commanders, seats, pasted: false, engine);
    }

    /// <summary>The two questions put to the engine about a list, each for a number of seats. Tests
    /// give other answers: no card of the pool that a deck may hold is judged by the seats every
    /// day (#4817).</summary>
    internal sealed record EngineChecks(
        Func<IEnumerable<string>, int, IReadOnlyList<UnsupportedCard>> Unsupported,
        Func<IReadOnlyList<DeckListEntry>, IReadOnlyList<DeckListEntry>, GameFormat, int, IReadOnlyList<DeckProblem>> Problems)
    {
        public static readonly EngineChecks Real = new(DeckSupport.Unsupported,
            (main, side, format, seats) => DeckCheck.Problems(main, side, format, CardPool.Value, seats));
    }

    private static DeckImportResult Judge(ParsedDeckList parsed, MatchFormat? format, IReadOnlyList<string>? commanders, int seats,
        bool pasted, EngineChecks checks)
    {
        var chosen = format ?? MatchFormat.Modern;
        var notes = parsed.Notes.ToList();
        if (parsed.HasCommander && !chosen.HasCommander)
        {
            chosen = MatchFormat.Commander;
            notes.Insert(0, $"This list has a commander, so it is checked as a {chosen.Name} deck.");
        }

        var unknown = new List<DeckListLine>();
        var main = Resolve(parsed.Main, unknown);
        var side = Resolve(parsed.Sideboard, unknown);
        unknown = Merge(unknown);
        var unknownNames = unknown.Select(u => u.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);

        var marked = new List<string>();
        if (chosen.HasCommander)
        {
            // A format with no sideboard needs no advice on writing one.
            notes.Remove(DeckListParser.NoSideboardNote);
            // A list with a commander heading says where its commander is, if it has one.
            var fromSideboard = pasted && !parsed.HasCommander
                ? FromSideboard(main, side, parsed.Companions.Select(PoolName).ToList(), chosen)
                : [];
            var listed = parsed.Commanders.Count > 0 ? parsed.Commanders.Select(PoolName).ToList() : fromSideboard;
            // A section nothing ends holds the whole deck: no card of it is taken as the commander.
            var inSection = listed.Distinct(StringComparer.OrdinalIgnoreCase).Count();
            if (inSection > 2)
            {
                notes.Add($"The commander section holds {inSection} cards, so none is marked. Click the commander.");
                listed = [];
            }
            // Marks of which the list holds none were made on another list: its own stand.
            var own = commanders?.Select(PoolName).ToList();
            if (own is { Count: > 0 } && !own.Any(n => main.Concat(side).Any(l => Same(l.Name, n)))) own = null;
            marked = (own ?? listed).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            // CR 903.5a — the commander is one of the deck's cards, wherever the list had it.
            foreach (var card in marked) MoveToMain(card, side, main);
            marked.RemoveAll(card => !main.Any(l => Same(l.Name, card)));
            if (fromSideboard.Count > 0 && fromSideboard.All(n => marked.Any(m => Same(m, n))))
                notes.Add($"{string.Join(" and ", fromSideboard)} read from the sideboard as the commander, where a Magic Online list keeps it.");
        }

        var copies = Merge(main.Concat(side).Where(l => !unknownNames.Contains(l.Name)));
        var count = copies.ToDictionary(l => l.Name, l => l.Count, StringComparer.Ordinal);
        var refused = checks.Unsupported(count.Keys, seats)
            .Select(c => new RefusedImportCard(c.Name, count[c.Name], c.Why))
            .OrderByDescending(c => c.Copies).ThenBy(c => c.Name, StringComparer.Ordinal)
            .ToList();

        // CR 100.2, 100.4, 903.5 — in the deck's format (#183), Modern unless said.
        var engine = checks.Problems(
            main.Select(l => new DeckListEntry(l.Name, l.Count, marked.Any(m => Same(m, l.Name)))).ToList(),
            side.Select(l => new DeckListEntry(l.Name, l.Count)).ToList(),
            chosen.Engine, seats);

        // A refused card is listed once, with the plain words; whatever else the engine says is shown.
        var named = refused.Select(r => r.Name).ToHashSet(StringComparer.Ordinal);
        var problems = engine
            .Where(p => p.Kind != DeckProblemKind.UnknownCard)
            .Where(p => !(p.Kind is DeckProblemKind.NotImplemented or DeckProblemKind.NotPlayable
                && p.CardName != null && named.Contains(CardNames.Resolve(p.CardName) ?? p.CardName)))
            .Select(p => p.CardName is { } card && !p.Message.Contains(card, StringComparison.OrdinalIgnoreCase)
                ? $"{card}: {p.Message}"
                : p.Message)
            .ToList();

        // The engine's whole answer decides, whatever the screen leaves out.
        var playable = parsed.Unreadable.Count == 0 && unknown.Count == 0 && engine.Count == 0 && refused.Count == 0;
        var name = DeckName.Shorten(parsed.Name ?? "") is { Length: > 0 } given ? given : DefaultName;
        var deck = playable
            ? new PlayableDeck(name, Copies(main).AsReadOnly(), Copies(side).AsReadOnly(), marked.AsReadOnly(), seats)
            : null;
        return new DeckImportResult(main, side, parsed.Unreadable, unknown, problems, refused, notes, deck)
        {
            Format = chosen,
            Name = name,
            LeftOut = parsed.LeftOut,
            Commanders = marked.Select(Card).ToList(),
            Candidates = chosen.HasCommander ? Candidates(main.Concat(side), marked) : [],
        };
    }

    // An MTGO list has no commander section: Magic Online keeps the commander in the sideboard. One
    // or two single legendary cards outside a deck that has room for them are read as the commander.
    private static List<string> FromSideboard(List<DeckListLine> main, List<DeckListLine> side,
        IReadOnlyList<string> companions, MatchFormat format)
    {
        var outside = side.Where(l => !companions.Any(c => Same(c, l.Name))).ToList();
        if (outside.Count is < 1 or > 2 || outside.Any(l => l.Count != 1)
            || main.Sum(l => l.Count) + outside.Count > format.Engine.DeckRules().MinimumCards
            || !outside.All(l => Pool(l.Name) is { } card && IsCandidate(card) && CompanionRestrictions.For(card.Name) == null))
            return [];
        var names = outside.Select(l => l.Name).ToList();
        foreach (var name in names) MoveToMain(name, side, main);
        return names;
    }

    /// <summary>The cards the player marked on <paramref name="markedOn"/> still stand for
    /// <paramref name="text"/>: it says the same of its commander, in its commander section and in
    /// its sideboard (where a Magic Online list keeps it). A list that says something else is read
    /// by its own.</summary>
    public static bool MarksStand(string markedOn, string text)
    {
        return Said(markedOn).SequenceEqual(Said(text), StringComparer.OrdinalIgnoreCase);

        static IEnumerable<string> Said(string list)
        {
            var parsed = DeckListParser.Parse(list);
            return parsed.Commanders.Order(StringComparer.OrdinalIgnoreCase)
                .Append("") // between the two parts, so a card that moves from one to the other counts
                .Concat(parsed.Sideboard.Select(l => l.Name).Order(StringComparer.OrdinalIgnoreCase));
        }
    }

    private static void MoveToMain(string name, List<DeckListLine> side, List<DeckListLine> main)
    {
        if (side.FirstOrDefault(l => Same(l.Name, name)) is not { } line) return;
        side.Remove(line);
        var already = main.FindIndex(l => Same(l.Name, name));
        if (already < 0) main.Add(line);
        else main[already] = main[already] with { Count = main[already].Count + line.Count };
    }

    private static List<CommanderCard> Candidates(IEnumerable<DeckListLine> lines, List<string> marked) =>
        lines.Select(l => l.Name).Distinct(StringComparer.OrdinalIgnoreCase)
            .Select(n => (Name: n, Card: Pool(n)))
            .Where(c => marked.Any(m => Same(m, c.Name)) || (c.Card != null && IsCandidate(c.Card)))
            .OrderBy(c => marked.FindIndex(m => Same(m, c.Name)) is var i and >= 0 ? i : marked.Count)
            .ThenBy(c => c.Card != null && DeckValidator.CanBeCommander(c.Card) ? 0 : 1)
            .ThenBy(c => c.Name, StringComparer.Ordinal)
            .Select(c => Card(c.Name))
            .ToList();

    // A legendary card (its front face), or one the engine says may be a commander.
    private static bool IsCandidate(CardEntity card) =>
        (card.TypeLine ?? "").Split("//")[0].Contains("Legendary", StringComparison.Ordinal)
        || DeckValidator.CanBeCommander(card);

    private static CommanderCard Card(string name)
    {
        var identity = Pool(name)?.Identity ?? ColorSet.Colorless;
        return new CommanderCard(name, new string("WUBRG".Where(c => (identity & ColorSets.OfLetter(c)) != 0).ToArray()));
    }

    private static CardEntity? Pool(string name) => CardPool.Value.GetByName(name);

    private static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    private static List<DeckListLine> Resolve(IEnumerable<DeckListLine> lines, List<DeckListLine> unknown) =>
        Merge(lines.Select(line =>
        {
            if (CardNames.Resolve(line.Name) is { } name) return line with { Name = name };
            unknown.Add(line);
            return line;
        }).ToList());

    // The engine's check takes one entry for each name.
    private static List<DeckListLine> Merge(IEnumerable<DeckListLine> lines) =>
        lines.GroupBy(l => l.Name, StringComparer.OrdinalIgnoreCase)
            .Select(g => new DeckListLine(g.Sum(l => l.Count), g.First().Name))
            .ToList();

    private static List<string> Copies(IEnumerable<DeckListLine> lines) =>
        lines.SelectMany(l => Enumerable.Repeat(l.Name, l.Count)).ToList();
}
