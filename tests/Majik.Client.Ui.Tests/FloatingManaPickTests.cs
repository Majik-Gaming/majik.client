using Majik.Client.Presentation.Prompts;
using Majik.Client.Ui.Interaction;
using Majik.Core.Api.Commands;
using Majik.Core.Api.Dtos;

namespace Majik.Client.Ui.Tests;

/// <summary>Which floating mana pays (CR 601.2h): the picker's rows, its plus and minus, and the
/// command it sends. The engine says what may pay (<c>FloatingChoice</c>); the client matches units
/// to the listed symbols and judges nothing else.</summary>
public sealed class FloatingManaPickTests
{
    private static ManaUnitDto Unit(string key, string mana, int floating = 1, bool treasure = false,
        bool snow = false, string? restriction = null, string? rider = null, string? lasts = null) =>
        new(key, mana, null, floating, restriction, rider, snow) { Treasure = treasure, Lasts = lasts };

    private static PayManaPrompt Prompt(IReadOnlyList<ManaUnitDto> units, IReadOnlyList<IReadOnlyList<string>> costs,
        (string Unit, string Pays)[] proposal, string total = "{1}{G}", IReadOnlyList<string>? listed = null) =>
        (PayManaPrompt)PromptClassifier.Classify(Make.Dto(nameof(ChooseManaCommand), nameof(CancelCastCommand)) with
        {
            ManaPayment = new ManaPaymentViewDto(null, Guid.NewGuid(), "Grizzly Bears", total, "{0}", true,
                Units: units, Proposal: new PaymentPlanDto([], proposal.Select(p => new UnitAssignmentDto(p.Unit, p.Pays)).ToList()))
            {
                FloatingChoice = new FloatingManaChoiceDto(listed ?? units.Select(u => u.Key).ToList(), costs),
            },
        });

    private static IReadOnlyList<IReadOnlyList<string>> Costs(params string[][] ways) => ways;

    private static int RowOf(FloatingManaPick pick, string name) =>
        pick.Rows.Select((r, i) => (r, i)).Single(x => x.r.Name == name).i;

    private static List<UnitAssignmentDto> Plan(FloatingManaPick pick) =>
        pick.Command().Should().BeOfType<ChooseManaCommand>().Which.Plan!.Assignments!.ToList();

    // Green from a Treasure, green and colorless; the engine proposes to keep the Treasure mana.
    private static FloatingManaPick Bears() => new(Prompt(
        [Unit("t", "{G}", treasure: true), Unit("g", "{G}"), Unit("c", "{C}")],
        Costs(["{G}", "{1}"]),
        [("g", "{G}"), ("c", "{1}")]));

    [Fact]
    public void Plus_OnTheTreasureRow_ReplacesTheGreenMana_NotTheColorless()
    {
        var pick = Bears();
        pick.Rows.Select(r => r.Name).Should().Equal("Green mana", "Green mana from a Treasure", "Colorless mana");

        pick.Plus(RowOf(pick, "Green mana from a Treasure")).Should().BeTrue();

        pick.Spent(RowOf(pick, "Green mana from a Treasure")).Should().Be(1);
        pick.Spent(RowOf(pick, "Green mana")).Should().Be(0);
        pick.Spent(RowOf(pick, "Colorless mana")).Should().Be(1);
        Plan(pick).Should().BeEquivalentTo([new UnitAssignmentDto("t", "{G}"), new UnitAssignmentDto("c", "{1}")]);
        pick.LeftLine.Should().Be("Left in your pool: {G}");
    }

    [Fact]
    public void Start_IsTheProposal_AndOnlyButtonsThatChangeSomethingAreEnabled()
    {
        var pick = Bears();
        var (green, treasure, colorless) = (RowOf(pick, "Green mana"), RowOf(pick, "Green mana from a Treasure"), RowOf(pick, "Colorless mana"));

        pick.Spent(green).Should().Be(1);
        pick.Spent(treasure).Should().Be(0);
        pick.Spent(colorless).Should().Be(1);
        pick.CanPlus(treasure).Should().BeTrue();
        pick.CanMinus(treasure).Should().BeFalse("none of it is spent");
        pick.CanPlus(green).Should().BeFalse("no green mana is left");
        pick.CanMinus(green).Should().BeTrue("the Treasure's green mana can take its place");
        pick.CanPlus(colorless).Should().BeFalse();
        // Without the colorless mana the two green ones pay.
        pick.CanMinus(colorless).Should().BeTrue();
        pick.Command().Should().BeEquivalentTo(new ChooseManaCommand([]));
    }

    [Fact]
    public void PlusThenMinus_RestoresTheProposal_AndTheEmptyCommandIsSent()
    {
        var pick = Bears();
        var treasure = RowOf(pick, "Green mana from a Treasure");

        pick.Plus(treasure);
        pick.Minus(treasure).Should().BeTrue();

        pick.Spent(treasure).Should().Be(0);
        pick.Spent(RowOf(pick, "Green mana")).Should().Be(1);
        var command = pick.Command().Should().BeOfType<ChooseManaCommand>().Subject;
        command.Plan.Should().BeNull("the counts are the proposal's: the engine pays what it proposed");
        command.SourceInstanceIds.Should().BeEmpty();
    }

    // {2/W}: one white mana, or two of anything (CR 107.4e): the number of mana changes with the way.
    [Fact]
    public void TwoOrWhite_ChangesTheWayAndTheNumberOfMana()
    {
        var pick = new FloatingManaPick(Prompt(
            [Unit("w", "{W}"), Unit("c", "{C}", floating: 2), Unit("tc", "{C}", treasure: true)],
            Costs(["{W}"], ["{1}", "{1}"]),
            [("w", "{W}")], total: "{2/W}"));
        var (white, colorless, treasure) = (RowOf(pick, "White mana"), RowOf(pick, "Colorless mana"), RowOf(pick, "Colorless mana from a Treasure"));

        pick.Plus(treasure).Should().BeTrue();
        pick.Spent(treasure).Should().Be(1);
        Plan(pick).Should().HaveCount(2).And.OnlyContain(a => a.Pays == "{1}");

        pick.Plus(white);
        pick.Plus(colorless);
        pick.Plus(colorless);
        pick.Spent(colorless).Should().BeGreaterThan(0);

        pick.Plus(white).Should().BeTrue();
        pick.Spent(white).Should().Be(1);
    }

    // {G/W}: white may pay where green did, and the listed symbol follows (CR 107.4e).
    [Fact]
    public void Hybrid_ChangesTheWay_AndTheSymbolSent()
    {
        var pick = new FloatingManaPick(Prompt(
            [Unit("tg", "{G}", treasure: true), Unit("w", "{W}")],
            Costs(["{W}"], ["{G}"]),
            [("w", "{W}")], total: "{G/W}"));

        pick.Plus(RowOf(pick, "Green mana from a Treasure")).Should().BeTrue();

        Plan(pick).Should().Equal(new UnitAssignmentDto("tg", "{G}"));
        pick.Spent(RowOf(pick, "White mana")).Should().Be(0);
    }

    [Fact]
    public void Rows_GroupEqualMana_AndKeepDifferentManaApart()
    {
        var pick = new FloatingManaPick(Prompt(
            [
                Unit("f1", "{G}", floating: 3), Unit("f2", "{G}", floating: 2), Unit("t", "{G}", treasure: true),
                Unit("s", "{G}", snow: true), Unit("ts", "{G}", treasure: true, snow: true),
                Unit("r", "{G}", restriction: "Can be spent only to cast creature spells"),
                Unit("x", "{G}", rider: "That spell can't be countered"),
                Unit("lc", "{G}", lasts: "Combat"), Unit("lt", "{G}", lasts: "Turn"),
                Unit("u", "{U}"),
            ],
            Costs(["{G}"]), [("f1", "{G}")], total: "{G}"));

        pick.Rows.Should().HaveCount(9, "the two keys of ordinary green mana share a row");
        var green = pick.Rows.Single(r => r is { Name: "Green mana", Detail: null });
        green.Total.Should().Be(5);
        pick.Rows.Select(r => r.Name).Should().Contain(
            ["Blue mana", "Green mana from a Treasure", "Green snow mana", "Green snow mana from a Treasure"]);
        pick.Rows.Select(r => r.Detail).Should().Contain(
            ["Can be spent only to cast creature spells", "That spell can't be countered",
                "Stays until end of combat", "Stays until end of turn"]);
        pick.Rows[0].Name.Should().Be("Blue mana", "rows run W, U, B, R, G, C");
        var names = pick.Rows.Select(r => r.Name).ToList();
        names.IndexOf("Green mana").Should().BeLessThan(names.IndexOf("Green mana from a Treasure"), "ordinary first");
    }

    [Fact]
    public void Words_SayWhatIsPaidFor_AndWhatStays()
    {
        var pick = new FloatingManaPick(Prompt(
            [Unit("g", "{G}"), Unit("t", "{G}", treasure: true), Unit("r", "{R}")],
            Costs(["{G}", "{1}"]), [("g", "{G}"), ("t", "{1}")], listed: ["g", "t"]));

        pick.Eyebrow.Should().Be("Paying for Grizzly Bears");
        pick.Title.Should().Be("Which mana do you spend?");
        pick.CostLine.Should().Be("Cost {1}{G}");
        pick.Rows.Select(r => r.Name).Should().Equal(["Green mana", "Green mana from a Treasure"], "unlisted mana has no row");
        pick.LeftLine.Should().Be("Left in your pool: {R}", "but it is left in the pool");

        var all = new FloatingManaPick(Prompt([Unit("g", "{G}", floating: 2)], Costs(["{G}", "{1}"]), [("g", "{G}"), ("g", "{1}")]));
        all.LeftLine.Should().Be("Nothing left in your pool");
    }

    [Fact]
    public void RandomPoolsAndCosts_AlwaysAFullPayment_AndEveryLegalSetIsReachedByPlus()
    {
        var random = new Random(1);
        string[] colours = ["{W}", "{U}", "{G}", "{C}"];
        var checkedSets = 0;
        for (var round = 0; round < 400; round++)
        {
            var units = Enumerable.Range(0, random.Next(2, 6))
                .Select(i => Unit("k" + i, colours[random.Next(colours.Length)], random.Next(1, 3),
                    treasure: random.Next(2) == 0, snow: random.Next(4) == 0))
                .ToList();
            var ways = RandomCosts(random);
            var all = units.SelectMany(u => Enumerable.Repeat(u, u.Floating)).ToList();
            var legal = LegalSets(all, ways).ToList();
            if (legal.Count == 0) continue;
            // As the engine does: a proposal that spends no more than it must.
            var fewest = legal.Min(s => s.Units.Count);
            var start = legal.First(s => s.Units.Count == fewest);
            var prompt = Prompt(units, ways, start.Plan);

            foreach (var target in legal)
            {
                var pick = new FloatingManaPick(prompt);
                pick.Rows.Should().NotBeEmpty();
                var want = pick.Rows.Select(row => target.Units.Count(u => row.Keys.Contains(u.Key))).ToList();
                for (var presses = 0; presses <= all.Count; presses++)
                {
                    var below = Enumerable.Range(0, want.Count).FirstOrDefault(i => pick.Spent(i) < want[i], -1);
                    if (below < 0) break;
                    pick.Plus(below).Should().BeTrue($"round {round}: {Describe(pick, want)}");
                    AssertFull(pick, units, ways);
                }
                Enumerable.Range(0, want.Count).Select(pick.Spent).Should().Equal(want, $"round {round}: {Describe(pick, want)}");
                checkedSets++;
            }
        }
        checkedSets.Should().BeGreaterThan(1000);

        static string Describe(FloatingManaPick pick, List<int> want) =>
            $"want {string.Join(",", want)} have {string.Join(",", Enumerable.Range(0, want.Count).Select(pick.Spent))} of " +
            string.Join(" | ", pick.Rows.Select(r => $"{r.Name} x{r.Total}"));
    }

    // Plus and minus both leave a payment the engine would take, whatever is pressed.
    [Fact]
    public void RandomPresses_AlwaysAFullPayment()
    {
        var random = new Random(2);
        string[] colours = ["{W}", "{U}", "{G}", "{C}"];
        for (var round = 0; round < 300; round++)
        {
            var units = Enumerable.Range(0, random.Next(2, 6))
                .Select(i => Unit("k" + i, colours[random.Next(colours.Length)], random.Next(1, 4), treasure: random.Next(2) == 0))
                .ToList();
            var ways = RandomCosts(random);
            var legal = LegalSets(units.SelectMany(u => Enumerable.Repeat(u, u.Floating)).ToList(), ways).ToList();
            if (legal.Count == 0) continue;
            var pick = new FloatingManaPick(Prompt(units, ways, legal[random.Next(legal.Count)].Plan));
            for (var press = 0; press < 12; press++)
            {
                var row = random.Next(pick.Rows.Count);
                var plus = random.Next(2) == 0;
                var before = pick.Spent(row);
                var enabled = plus ? pick.CanPlus(row) : pick.CanMinus(row);
                (plus ? pick.Plus(row) : pick.Minus(row)).Should().Be(enabled);
                if (enabled)
                    Math.Sign(pick.Spent(row) - before).Should().Be(plus ? 1 : -1, "an enabled button moves its row");
                else pick.Spent(row).Should().Be(before);
                AssertFull(pick, units, ways);
            }
        }
    }

    // Polynomial matching, never subsets: a counter, not the clock.
    [Fact]
    public void ManyUnits_X30_AndFiveTwoWaySymbols_StaysWithinUnitsTimesSymbolsTimesWays()
    {
        string[] colours = ["{W}", "{U}", "{B}", "{R}", "{G}"];
        var units = colours.SelectMany((c, i) => new[] { Unit("o" + i, c, 4), Unit("t" + i, c, 4, treasure: true) }).ToList();
        units.Sum(u => u.Floating).Should().Be(40);
        // Five hybrid symbols, each either of two colours: 32 ways, each with X = 30 generic mana.
        var ways = Enumerable.Range(0, 32).Select(mask => (IReadOnlyList<string>)
            Enumerable.Range(0, 5).Select(i => colours[(mask >> i & 1) == 0 ? i : (i + 1) % 5])
                .Concat(Enumerable.Repeat("{1}", 30)).ToList()).ToList();
        var proposal = ways[0].Select(symbol => (Unit: symbol == "{1}" ? "" : "o" + Array.IndexOf(colours, symbol), Pays: symbol)).ToList();
        var left = units.ToDictionary(u => u.Key, u => u.Floating);
        for (var i = 0; i < proposal.Count; i++)
        {
            if (proposal[i].Pays != "{1}") { left[proposal[i].Unit]--; continue; }
            var key = left.First(p => p.Value > 0).Key;
            left[key]--;
            proposal[i] = (key, "{1}");
        }
        var pick = new FloatingManaPick(Prompt(units, ways, [.. proposal]));
        var bound = units.Sum(u => u.Floating) * ways[0].Count * ways.Count;

        pick.Rows.Should().HaveCount(10);
        for (var row = 0; row < pick.Rows.Count; row++)
        {
            var before = pick.MatchingSteps;
            var pressed = pick.Plus(row) || pick.Minus(row);
            // One press and the two buttons of every row asked again afterwards.
            for (var i = 0; i < pick.Rows.Count; i++) { pick.CanPlus(i); pick.CanMinus(i); }
            var simulations = 2 * pick.Rows.Count + (pressed ? 2 : 0);
            (pick.MatchingSteps - before).Should().BeLessThanOrEqualTo((long)bound * simulations);
        }
    }

    private static List<IReadOnlyList<string>> RandomCosts(Random random)
    {
        string[] colours = ["{W}", "{G}"];
        var fixedPart = new List<string>();
        if (random.Next(2) == 0) fixedPart.Add(colours[random.Next(2)]);
        for (var i = random.Next(0, 3); i > 0; i--) fixedPart.Add("{1}");
        if (random.Next(5) == 0) fixedPart.Add("{S}");
        return random.Next(3) switch
        {
            0 => [[.. fixedPart, "{1}"]],
            1 => [[.. fixedPart, "{W}"], [.. fixedPart, "{G}"]], // {G/W}
            _ => [[.. fixedPart, "{W}"], [.. fixedPart, "{1}", "{1}"]], // {2/W}
        };
    }

    private static bool Takes(ManaUnitDto unit, string symbol) =>
        symbol == "{1}" || (symbol == "{S}" ? unit.Snow : unit.Mana == symbol);

    private static List<UnitAssignmentDto>? Match(List<ManaUnitDto> set, IReadOnlyList<string> way)
    {
        if (set.Count != way.Count) return null;
        var used = new bool[set.Count];
        var plan = new List<UnitAssignmentDto>();
        return Pay(0) ? plan : null;

        bool Pay(int symbol)
        {
            if (symbol == way.Count) return true;
            for (var i = 0; i < set.Count; i++)
            {
                if (used[i] || !Takes(set[i], way[symbol])) continue;
                used[i] = true;
                plan.Add(new(set[i].Key, way[symbol]));
                if (Pay(symbol + 1)) return true;
                used[i] = false;
                plan.RemoveAt(plan.Count - 1);
            }
            return false;
        }
    }

    // Every multiset of units (by kind) that pays one of the ways.
    private static IEnumerable<(List<ManaUnitDto> Units, (string, string)[] Plan)> LegalSets(List<ManaUnitDto> all,
        IReadOnlyList<IReadOnlyList<string>> ways)
    {
        var seen = new HashSet<string>();
        for (var mask = 1; mask < 1 << all.Count; mask++)
        {
            var set = Enumerable.Range(0, all.Count).Where(i => (mask >> i & 1) == 1).Select(i => all[i]).ToList();
            if (!seen.Add(string.Join(",", set.Select(u => u.Key).Order()))) continue;
            foreach (var way in ways)
                if (Match(set, way) is { } plan)
                {
                    yield return (set, [.. plan.Select(a => (a.Unit, a.Pays))]);
                    break;
                }
        }
    }

    private static void AssertFull(FloatingManaPick pick, List<ManaUnitDto> units, IReadOnlyList<IReadOnlyList<string>> ways)
    {
        var plan = pick.Assignments;
        foreach (var group in plan.GroupBy(a => a.Unit))
            group.Count().Should().BeLessThanOrEqualTo(units.Single(u => u.Key == group.Key).Floating);
        plan.Should().OnlyContain(a => Takes(units.Single(u => u.Key == a.Unit), a.Pays));
        ways.Should().Contain(way => way.Order().SequenceEqual(plan.Select(a => a.Pays).Order()));
    }
}
