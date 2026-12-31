using Majik.Client.Session.Decks;
using Majik.Core.Api;
using Majik.Core.CardData;
using Majik.Core.Rules;

namespace Majik.Client.Session.Tests;

/// <summary>What the engine says of the whole pool for the deck builder: what is playable at a
/// table's seats, and what a commander's deck may hold.</summary>
[Collection(EngineSessionCollection.Name)]
public class PoolAnswersTests
{
    private static IReadOnlyList<string> Pool() =>
        CardPool.Value.Search(null, implementedOnly: false, int.MaxValue).Select(c => c.Name).ToList();

    private static async Task<IReadOnlySet<string>> Confirmed(PoolAnswers answers, int seats)
    {
        await answers.Confirmation(seats);
        var playable = answers.Playable(seats)!;
        playable.Failed.Should().BeNull();
        playable.Confirmed.Should().BeTrue();
        return playable.Names;
    }

    [Fact]
    public async Task TheNameOnlyAnswer_IsShownFirst_AndARefusedCardLeavesAsItsChunkIsConfirmed()
    {
        var names = Enumerable.Range(0, 450).Select(i => $"Card {i}").ToList();
        using var second = new ManualResetEventSlim();
        using var reached = new ManualResetEventSlim();
        var chunks = new List<int>();
        var answers = new PoolAnswers(() => names, n => n == "Card 449", (chunk, seats) =>
        {
            chunks.Add(chunk.Count);
            if (chunks.Count == 2) { reached.Set(); second.Wait(); }
            return chunk.Where(n => n is "Card 3" or "Card 300").Select(n => new UnsupportedCard(n, "no")).ToList();
        });

        var done = answers.Confirmation(2);
        reached.Wait();
        var partly = answers.Playable(2)!;
        second.Set();
        await done;

        partly.Confirmed.Should().BeFalse();
        partly.Names.Should().HaveCount(448).And.Contain("Card 300").And.NotContain("Card 3").And.NotContain("Card 449");
        chunks.Should().Equal(200, 200, 49);
        answers.Playable(2)!.Names.Should().HaveCount(447).And.NotContain("Card 300");
        partly.Names.Should().Contain("Card 300", "an answer handed out does not change under its reader");
    }

    [Fact]
    public async Task TheWork_RunsBelowNormalPriority_OffTheCallersThread()
    {
        var on = new List<(int Thread, ThreadPriority Priority)>();
        var answers = new PoolAnswers(() => ["A"], _ => false, (_, _) =>
        {
            on.Add((Environment.CurrentManagedThreadId, Thread.CurrentThread.Priority));
            return [];
        });

        await answers.Confirmation(2);

        on.Should().ContainSingle().Which.Priority.Should().Be(ThreadPriority.BelowNormal);
        on[0].Thread.Should().NotBe(Environment.CurrentManagedThreadId);
    }

    [Fact]
    public async Task AFailedConfirmation_IsSaid_AndAskedAgain()
    {
        var broken = true;
        var answers = new PoolAnswers(() => ["A"], _ => false,
            (_, _) => broken ? throw new InvalidOperationException("broken") : []);

        await answers.Confirmation(2);
        var failed = answers.Playable(2)!;
        broken = false;
        await answers.Confirmation(2);

        failed.Failed.Should().Contain("broken");
        failed.Confirmed.Should().BeFalse();
        answers.Playable(2)!.Failed.Should().BeNull();
        answers.Playable(2)!.Confirmed.Should().BeTrue();
    }

    [Fact]
    public async Task TheWholePool_IsConfirmed_AtFourSeats()
    {
        var names = await Confirmed(PoolAnswers.Shared, 4);

        names.Should().Contain("Forest").And.Contain("Lightning Bolt");
        names.Count.Should().BeGreaterThan(4000);
        DeckSupport.Unsupported(names.Take(50), 4).Should().BeEmpty();
        // Which cards a game refuses changes with the engine, down to none, so the engine is asked.
        DeckSupport.Unsupported(Pool().Where((_, i) => i % 50 == 0), 4).Should().NotContain(c => names.Contains(c.Name));
    }

    // #4817: a card can be proved for two players and not for more. Which cards are changes with
    // the engine, down to none, so the engine's answer is scripted (as in DeckLibraryTests).
    [Fact]
    public async Task ACardRefusedAtFourSeats_IsOfferedForTwo_AndNotForFour_AndTheDecksVerdictChanges()
    {
        static IReadOnlyList<UnsupportedCard> FromThreeSeats(IEnumerable<string> names, int seats) =>
            seats > 2 && names.Contains("Plains") ? [new("Plains", "Not proved")] : [];
        var answers = new PoolAnswers(() => ["Plains", "Forest"], _ => false, FromThreeSeats);
        var checks = DeckImport.EngineChecks.Real with { Unsupported = FromThreeSeats };
        var verdict = new DeckVerdict((deck, format, seats) => DeckImport.Check(deck, format, seats, null, checks));
        var deck = new SavedDeck("d", "D", "commander", ["Isamaru, Hound of Konda"],
            [new(1, "Isamaru, Hound of Konda"), new(99, "Plains")], []);

        (await Confirmed(answers, 2)).Should().Contain("Plains");
        (await Confirmed(answers, 4)).Should().NotContain("Plains").And.Contain("Forest");
        verdict.Ask(deck, MatchFormat.Commander, 2);
        await verdict.Idle;
        var two = verdict.Latest!.Result!;
        verdict.Ask(deck, MatchFormat.Commander, 4);
        await verdict.Idle;

        two.Deck.Should().NotBeNull();
        verdict.Latest!.Result!.Deck.Should().BeNull();
        verdict.Latest.Result.Refused.Should().ContainSingle().Which.Name.Should().Be("Plains");
    }

    // The short cut the builder takes: the name alone says what a game refuses. Fails when an engine
    // change breaks it.
    [Theory]
    [InlineData(2)]
    [InlineData(4)]
    public void TheNameOnlyRules_AgreeWithAGamesCheck(int seats)
    {
        var sample = Pool().Where((_, i) => i % 50 == 0).ToList();
        var refused = DeckSupport.Unsupported(sample, seats).Select(c => c.Name).ToHashSet();
        var never = DeckValidator.Check([.. sample.Select(n => new DeckListEntry(n, 1))], [], GameFormat.Commander, CardPool.Value)
            .Where(p => p.Kind == DeckProblemKind.NotADeckCard).Select(p => p.CardName).ToHashSet();

        var differ = sample.Where(n => !never.Contains(n))
            .Where(n => (CardImplementation.RefusalOf(n) != null) != refused.Contains(n))
            // #4817: the name alone does not say what a table of three or more refuses.
            .Where(n => !(seats > 2 && ThreeSeatProofs.RefusalOf(n) != null));

        differ.Should().BeEmpty();
    }

    private static Task<IReadOnlyDictionary<string, string>> NotAllowed(params string[] commanders) => PoolAnswers.Shared.NotAllowedWith(commanders);

    [Fact]
    public async Task ACardTwoNames_IsNeverOffered()
    {
        var doubled = Pool().Where(n => n.Split(" // ") is [var a, var b] && a == b).ToList();

        var not = await NotAllowed();

        doubled.Should().NotBeEmpty();
        not.Keys.Should().Contain(doubled);
    }

    [Theory]
    // CR 903.5d — a basic land type outside the identity.
    [InlineData("Ghalta, Primal Hunger", "Stomping Ground", "basic land type")]
    // Its only red symbol is in its rules text.
    [InlineData("Ghalta, Primal Hunger", "Kessig Wolf Run", "colour identity")]
    // Its red is on its back face.
    [InlineData("Isamaru, Hound of Konda", "Archangel Avacyn // Avacyn, the Purifier", "colour identity")]
    // CR 903.4, 903.5c — a colourless commander.
    [InlineData("Kozilek, Butcher of Truth", "Llanowar Elves", "colour identity")]
    [InlineData("Kozilek, Butcher of Truth", "Forest", "basic land type")]
    [InlineData("Ghalta, Primal Hunger", "Black Lotus", "banned")]
    public async Task ACardOutsideTheCommandersRules_IsNotAllowed_InTheEnginesWords(string commander, string card, string why)
    {
        (await NotAllowed(commander)).Should().ContainKey(card).WhoseValue.Should().Contain(why);
    }

    [Theory]
    [InlineData("Ghalta, Primal Hunger", "Forest")]
    [InlineData("Ghalta, Primal Hunger", "Llanowar Elves")]
    [InlineData("Kozilek, Butcher of Truth", "Sol Ring")]
    [InlineData("Kozilek, Butcher of Truth", "Wastes")]
    public async Task ACardTheDeckMayHold_IsAllowed(string commander, string card) =>
        (await NotAllowed(commander)).Should().NotContainKey(card);

    // CR 702.124 — the colours of a pair count together; each alone would refuse the other's.
    [Fact]
    public async Task APair_IsAllowedTheColoursOfBoth()
    {
        const string White = "Prava of the Steel Legion", Red = "Rograkh, Son of Rohgahh";
        (await NotAllowed(Red)).Should().ContainKey("Swords to Plowshares");

        var not = await NotAllowed(Red, White);

        not.Should().NotContainKeys("Swords to Plowshares", "Lightning Bolt", White, Red);
        not.Should().ContainKey("Llanowar Elves");
    }

    [Fact]
    public async Task ForAMonoWhiteCommander_NoOffColourAndNoRefusedCard_IsOffered()
    {
        const string Commander = "Isamaru, Hound of Konda";
        var browser = await CardBrowser.Shared;
        var playable = await Confirmed(PoolAnswers.Shared, 4);

        var offered = browser.Search(new CardQuery("", playable, await NotAllowed(Commander)));

        offered.Count.Should().BeGreaterThan(1000);
        offered.Where(n => browser.Find(n)!.ColorIdentity is not ("" or "W")).Should().BeEmpty();
        CardPlayability.RefusedIn(offered, CardPool.Value, 4).Should().BeEmpty();
        offered.Should().NotContain(["Delver of Secrets // Insectile Aberration", "Geist of Saint Traft", "Heroic Intervention"]);
    }

    [Fact]
    public async Task EveryCardOffered_IsOneTheDeckCheckTakes()
    {
        const string Commander = "Ghalta, Primal Hunger";
        var playable = await Confirmed(PoolAnswers.Shared, 4);
        var not = await NotAllowed(Commander);
        var offered = playable.Where(n => !not.ContainsKey(n) && n != Commander).Order(StringComparer.Ordinal).ToList();

        var problems = DeckCheck.Problems(
            [new DeckListEntry(Commander, 1, true), .. offered.Select(n => new DeckListEntry(n, 1))], [],
            GameFormat.Commander, CardPool.Value, 4);

        offered.Count.Should().BeGreaterThan(1000);
        problems.Where(p => p.CardName != null && p.CardName != Commander).Should().BeEmpty();
    }

    [Fact]
    public void TheAnswers_ForNoCommander_AndForTheNewest_AreKept_AndNoOthers()
    {
        var answers = new PoolAnswers(() => ["Forest"], _ => false, (_, _) => []);
        var none = answers.NotAllowedWith();
        var first = answers.NotAllowedWith("Ghalta, Primal Hunger");
        answers.NotAllowedWith("ghalta, primal hunger").Should().BeSameAs(first);

        var second = answers.NotAllowedWith("Isamaru, Hound of Konda");

        answers.NotAllowedWith("Isamaru, Hound of Konda").Should().BeSameAs(second);
        answers.NotAllowedWith().Should().BeSameAs(none);
        answers.NotAllowedWith("Ghalta, Primal Hunger").Should().NotBeSameAs(first, "each holds thousands of messages");
    }
}
