using Majik.Client.Presentation.Match;
using Majik.Client.Presentation.Prompts;
using Majik.Core.Api.Commands;
using Majik.Core.Api.Dtos;

namespace Majik.Client.Ui.Interaction;

/// <summary>One kind of floating mana of the picker: equal for the rules and for the eye.</summary>
public sealed record ManaRow(string Mana, string Name, string? Detail, int Total, IReadOnlyList<string> Keys);

/// <summary>
/// Which floating mana pays (CR 601.2h), at a prompt with a <see cref="PayManaPrompt.FloatingChoice"/>:
/// how much of each kind is spent, starting on the engine's proposal. The engine says which units may
/// pay and each way to pay (one symbol for each unit); this only matches units to those symbols, so
/// the payment is always complete. Plus spends one more of a kind in place of another, minus the
/// reverse, and a button is enabled only when pressing it moves its row.
/// </summary>
public sealed class FloatingManaPick
{
    private static readonly string[] Colours = ["{W}", "{U}", "{B}", "{R}", "{G}", "{C}"];
    private static readonly string[] ColourWords = ["White", "Blue", "Black", "Red", "Green", "Colorless"];

    /// <summary>One floating unit.</summary>
    private sealed record Single(string Key, int Row, string Mana, bool Snow);

    /// <summary>A full payment: each unit spent with the symbol it pays.</summary>
    private sealed record Payment(IReadOnlyList<(int Unit, string Pays)> Spent, IReadOnlyList<int> Pins);

    private readonly PayManaPrompt _prompt;
    private readonly List<Single> _units = [];
    private readonly IReadOnlyList<IReadOnlyList<string>> _ways;
    private readonly IReadOnlyList<int> _proposed;
    private Payment _now;

    public FloatingManaPick(PayManaPrompt prompt)
    {
        ArgumentNullException.ThrowIfNull(prompt);
        _prompt = prompt;
        var choice = prompt.FloatingChoice ?? throw new ArgumentException("The prompt has no floating-mana choice.", nameof(prompt));
        _ways = choice.Costs;
        var listed = choice.Units.ToHashSet();
        var kinds = (prompt.Raw.ManaPayment!.Units ?? [])
            .Where(u => listed.Contains(u.Key) && u.Floating > 0)
            .GroupBy(u => (u.Mana, u.Treasure, u.Snow, u.Restriction, u.Rider, u.Lasts))
            .OrderBy(g => Order(g.Key.Mana))
            .ThenBy(g => g.Key.Treasure)
            .ToList();
        var rows = new List<ManaRow>();
        foreach (var kind in kinds)
        {
            var (mana, treasure, snow, restriction, rider, lasts) = kind.Key;
            var colour = Order(mana) < ColourWords.Length ? ColourWords[Order(mana)] : mana;
            var name = $"{colour}{(snow ? " snow" : "")} mana{(treasure ? " from a Treasure" : "")}";
            var detail = string.Join("  ·  ", new[]
            {
                restriction, rider,
                lasts switch { "Combat" => "Stays until end of combat", "Turn" => "Stays until end of turn", _ => lasts },
            }.Where(line => !string.IsNullOrWhiteSpace(line)));
            foreach (var unit in kind)
                for (var i = 0; i < unit.Floating; i++)
                    _units.Add(new Single(unit.Key, rows.Count, mana, snow));
            rows.Add(new ManaRow(mana, name, detail.Length > 0 ? detail : null, kind.Sum(u => u.Floating),
                kind.Select(u => u.Key).ToList()));
        }
        Rows = rows;
        _now = Proposed();
        _proposed = Counts(_now);
    }

    public IReadOnlyList<ManaRow> Rows { get; }

    /// <summary>The payment as it stands, as the plan would send it.</summary>
    public IReadOnlyList<UnitAssignmentDto> Assignments =>
        _now.Spent.Select(s => new UnitAssignmentDto(_units[s.Unit].Key, s.Pays)).ToList();

    /// <summary>Symbols visited while matching, for the performance bound.</summary>
    public long MatchingSteps { get; private set; }

    public string Eyebrow => $"Paying for {_prompt.Raw.ManaPayment!.SourceName}";

    public string Title => "Which mana do you spend?";

    public string CostLine => $"Cost {_prompt.Raw.ManaPayment!.TotalCost}";

    /// <summary>Everything floating that this payment leaves, also mana that could not pay it.</summary>
    public string LeftLine
    {
        get
        {
            var spent = _now.Spent.GroupBy(s => _units[s.Unit].Key).ToDictionary(g => g.Key, g => g.Count());
            var left = (_prompt.Raw.ManaPayment!.Units ?? [])
                .OrderBy(u => Order(u.Mana))
                .SelectMany(u => Enumerable.Repeat(u.Mana, Math.Max(0, u.Floating - spent.GetValueOrDefault(u.Key))))
                .ToList();
            return left.Count == 0 ? "Nothing left in your pool" : $"Left in your pool: {string.Join(" ", left)}";
        }
    }

    /// <summary>How many of row <paramref name="row"/> are spent.</summary>
    public int Spent(int row) => _now.Spent.Count(s => _units[s.Unit].Row == row);

    public bool CanPlus(int row) => Raised(row) != null;

    public bool CanMinus(int row) => Lowered(row) != null;

    /// <summary>Spend one more of the row; false when nothing would change.</summary>
    public bool Plus(int row) => Take(Raised(row));

    /// <summary>Spend one fewer of the row; false when nothing would change.</summary>
    public bool Minus(int row) => Take(Lowered(row));

    /// <summary>The empty answer (the engine's proposal) when each row spends what was proposed, else
    /// the plan naming the units.</summary>
    public GameCommand Command() => Counts(_now).SequenceEqual(_proposed) ? Intents.AutoPayMana() : Intents.PayFloating(Assignments);

    private bool Take(Payment? next)
    {
        if (next == null) return false;
        _now = next;
        return true;
    }

    private static int Order(string mana) => Array.IndexOf(Colours, mana) is var i and >= 0 ? i : Colours.Length;

    private List<int> Counts(Payment payment) =>
        Enumerable.Range(0, Rows.Count).Select(row => payment.Spent.Count(s => _units[s.Unit].Row == row)).ToList();

    private Payment Proposed()
    {
        var spent = new List<(int, string)>();
        var used = new HashSet<int>();
        foreach (var assignment in _prompt.Raw.ManaPayment!.Proposal?.Assignments ?? [])
        {
            var unit = Enumerable.Range(0, _units.Count).FirstOrDefault(i => _units[i].Key == assignment.Unit && !used.Contains(i), -1);
            if (unit < 0) break;
            used.Add(unit);
            spent.Add((unit, assignment.Pays));
        }
        // The engine always proposes one of the choices; without it, the first full payment.
        return spent.Count > 0 ? new Payment(spent, []) : Solve([.. Enumerable.Range(0, _units.Count)], [], -1, _ => true) ?? new Payment([], []);
    }

    private Payment? Raised(int row)
    {
        var spent = _now.Spent.Select(s => s.Unit).ToHashSet();
        var clicked = Enumerable.Range(0, _units.Count).FirstOrDefault(i => _units[i].Row == row && !spent.Contains(i), -1);
        if (clicked < 0) return null;
        List<int> pins = [clicked, .. _now.Pins.Where(p => p != clicked)];
        var mana = _units[clicked].Mana;
        // The clicked kind first, then what is spent of another type: green Treasure mana takes the
        // place of green mana, not of colorless.
        var order = Ordered(pins, i => spent.Contains(i)
            ? _units[i].Row == row ? 0 : _units[i].Mana != mana ? 1 : 2
            : 3);
        var before = Spent(row);
        bool Moves(IReadOnlyCollection<int> units) => units.Count(i => _units[i].Row == row) > before;
        return Solve(order, pins, -1, Moves) is { } next && Moves([.. next.Spent.Select(s => s.Unit)]) ? next : null;
    }

    private Payment? Lowered(int row)
    {
        var spent = _now.Spent.Select(s => s.Unit).ToHashSet();
        // One not asked for by a plus, else the one asked for longest ago.
        var removed = spent.Where(i => _units[i].Row == row)
            .OrderByDescending(i => _now.Pins.Contains(i) ? IndexIn(_now.Pins, i) : int.MaxValue)
            .ThenByDescending(i => i)
            .Select(i => (int?)i).FirstOrDefault();
        if (removed is not { } out_) return null;
        List<int> pins = [.. _now.Pins.Where(p => p != out_)];
        var mana = _units[out_].Mana;
        var order = Ordered(pins, i => i == out_ ? 6
            : spent.Contains(i) ? _units[i].Row == row ? 0 : _units[i].Mana != mana ? 1 : 2
            : _units[i].Row == row ? 5 : _units[i].Mana == mana ? 3 : 4);
        var before = Spent(row);
        bool Moves(IReadOnlyCollection<int> units) => units.Count(i => _units[i].Row == row) < before;
        return Solve(order, pins, out_, Moves) is { } next && Moves([.. next.Spent.Select(s => s.Unit)]) ? next : null;

        static int IndexIn(IReadOnlyList<int> list, int value) => list.TakeWhile(x => x != value).Count();
    }

    /// <summary>The units, pinned first (latest first), the rest by <paramref name="rank"/>.</summary>
    private List<int> Ordered(List<int> pins, Func<int, int> rank) =>
        [.. pins, .. Enumerable.Range(0, _units.Count).Where(i => !pins.Contains(i)).OrderBy(rank)];

    /// <summary>For each way to pay, the units taken in order while they can still be matched to its
    /// symbols; the way that keeps the pinned units, then one that <paramref name="moves"/> the pressed
    /// row, then one without <paramref name="removed"/>, then the fewest units, then the engine's order.</summary>
    private Payment? Solve(List<int> order, IReadOnlyList<int> pins, int removed, Func<IReadOnlyCollection<int>, bool> moves)
    {
        Payment? best = null;
        var bestScore = "";
        foreach (var way in _ways)
        {
            var owner = new int[way.Count];
            Array.Fill(owner, -1);
            var taken = 0;
            var seen = new bool[way.Count];
            // A unit that found no symbol, and every unit like it, finds none later either.
            var refused = new HashSet<(string, bool)>();
            foreach (var unit in order)
            {
                if (taken == way.Count) break;
                var like = (_units[unit].Mana, _units[unit].Snow);
                if (refused.Contains(like)) continue;
                Array.Clear(seen);
                if (Augment(unit, way, owner, seen)) taken++;
                else refused.Add(like);
            }
            if (taken < way.Count) continue;
            var units = owner.ToHashSet();
            // Compared as text: '0' (kept, or moved) before '1', pin by pin.
            var score = string.Concat(pins.Select(p => units.Contains(p) ? '0' : '1'))
                + (moves(units) ? '0' : '1')
                + (units.Contains(removed) ? '1' : '0') + way.Count.ToString("D9", System.Globalization.CultureInfo.InvariantCulture);
            if (best != null && string.CompareOrdinal(score, bestScore) >= 0) continue;
            best = new Payment(owner.Select((unit, symbol) => (unit, way[symbol])).ToList(), [.. pins.Where(units.Contains)]);
            bestScore = score;
        }
        return best;
    }

    // An augmenting path: the unit takes a free symbol, or one whose unit can move to another.
    private bool Augment(int unit, IReadOnlyList<string> way, int[] owner, bool[] seen)
    {
        for (var symbol = 0; symbol < way.Count; symbol++)
        {
            if (seen[symbol] || !Takes(_units[unit], way[symbol])) continue;
            seen[symbol] = true;
            MatchingSteps++;
            if (owner[symbol] >= 0 && !Augment(owner[symbol], way, owner, seen)) continue;
            owner[symbol] = unit;
            return true;
        }
        return false;
    }

    // FloatingChoice's symbols: {1} any unit, {S} a snow unit, else a unit of that type.
    private static bool Takes(Single unit, string symbol) => symbol switch
    {
        "{1}" => true,
        "{S}" => unit.Snow,
        _ => unit.Mana == symbol,
    };
}
