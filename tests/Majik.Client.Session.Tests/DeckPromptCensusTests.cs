using System.Text.Json;
using Majik.Client.Presentation.Prompts;
using Majik.Client.Session.Scripting;
using Majik.Core.Api.Commands;
using Majik.Core.Api.Dtos;
using Xunit.Abstractions;

namespace Majik.Client.Session.Tests;

/// <summary>
/// The owner's two decks (Yawg and Burn), main deck and sideboard (the 75), played by the scripted
/// player (<see cref="AnswerPolicy.Thorough"/>: it also activates every ability offered) in both
/// seats. Every prompt it meets must be one the client classifies (never <see cref="UnknownPrompt"/>);
/// every card of the human's 75 must be cast or played; and the mechanics the owner named must be
/// reached in a real game (not inferred): the pay-X-life chooser (Toxic Deluge), the pick an
/// opponent's edict asks for (Sheoldred's Edict), and a modal spell's mode followed by its targets.
/// <para>First the main decks (seeds 1-20); then sideboard-heavy variants (the bot plays its whole
/// sideboard; the human plays every card of its 75 not yet seen, three copies each, then main-deck
/// filler; once only a fused cast is missing, its lands and that card) until everything is seen or
/// <see cref="MaxVariantGames"/> is reached. The output is a
/// census (prompt kinds, options, choices), a per-card table (how often cast or played, the
/// prompts it produced) and the bot's reversed casts per game.</para>
/// </summary>
[Collection(EngineSessionCollection.Name)]
[Trait("Category", "FullGame")]
[Trait("WholeBotGames", "Census: counts over many seeds which prompts and cards whole games of the shipped decks reach.")]
public sealed class DeckPromptCensusTests(ITestOutputHelper output)
{
    private const int MainGames = 20;
    private const int MaxVariantGames = 60;

    /// <summary>What a pairing must reach, by the human's deck: each fact with the cards of the
    /// human's 75 that reach it, or that it needs (put first in the sideboard games until it is reached).</summary>
    private static readonly Dictionary<string, (string Fact, string[] Cards)[]> Required = new()
    {
        ["Yawg"] =
        [
            ("x: Toxic Deluge", ["Toxic Deluge"]),
            ("x: Assaultron Invader", ["Assaultron Invader"]),
            ("notice: Cannot cast", ["Toxic Deluge"]),
            ("modes: Sheoldred's Edict", ["Sheoldred's Edict"]),
            ("ability: Grist, the Hunger Tide|ability 1 (+1)", ["Grist, the Hunger Tide"]),
            ("ability: Grist, the Hunger Tide|ability 2 (-2)", ["Grist, the Hunger Tide"]),
            ("ability: Grist, the Hunger Tide|ability 3 (-5)", ["Grist, the Hunger Tide"]),
        ],
        ["Burn"] =
        [
            ("pick: bot's Sheoldred's Edict", ["Goblin Guide", "Monastery Swiftspear", "Eidolon of the Great Revel"]),
            ("modal targets: Boros Charm", ["Boros Charm"]),
            ("cast split-right: Wear // Tear", ["Wear // Tear"]),
            ("cast fuse: Wear // Tear", ["Wear // Tear"]),
        ],
    };

    /// <summary>Cards the bot also plays in the sideboard games, by its deck: targets a card of the
    /// human's 75 needs and the bot's own 75 seldom puts on the battlefield (Smash to Smithereens
    /// needs an artifact).</summary>
    private static readonly Dictionary<string, string[]> BotTargets = new()
    {
        ["Yawg"] = ["Walking Ballista", "Dredger\'s Insight"],
        ["Burn"] = [],
    };

    /// <summary>Facts an engine defect keeps out of reach, by the human's deck: printed in the
    /// output, not required, and a failure once reached (then move them to <see cref="Required"/>).
    /// None today: Walking Ballista's (the deck's Assaultron Invader) X prompt is reached since the
    /// engine moved past 60961172c.</summary>
    private static readonly Dictionary<string, string[]> EngineGaps = new()
    {
        ["Yawg"] = [],
        ["Burn"] = [],
    };

    private static readonly HashSet<Type> Unattributed =
        [typeof(PriorityPrompt), typeof(MulliganPrompt), typeof(AttackersPrompt), typeof(BlockersPrompt)];

    [Theory]
    [InlineData("Yawg", "Burn")]
    [InlineData("Burn", "Yawg")]
    public async Task EveryCardOfThe75_IsPlayed_AndEveryPromptClassifies(string deck, string botDeck)
    {
        var main = BuiltInDecks.GetCardNames(deck);
        var side = BuiltInDecks.GetSideboardNames(deck);
        var seventyFive = main.Concat(side).Distinct().OrderBy(n => n, StringComparer.Ordinal).ToList();
        var census = new SortedDictionary<string, int>(StringComparer.Ordinal);
        var perCard = seventyFive.ToDictionary(n => n, _ => new CardRecord(), StringComparer.Ordinal);
        // A game names a card as it is printed in the pool ("Walking Ballista" for the deck's
        // "Assaultron Invader") and a split card by the half being cast ("Wear").
        var canon = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var n in seventyFive)
        {
            canon[n] = n;
            canon.TryAdd(Majik.Core.CardData.CardNameAliases.Resolve(n), n);
            foreach (var half in n.Split(" // ")) canon.TryAdd(half, n);
        }
        string Canon(string name) => canon.GetValueOrDefault(name, name);
        var facts = new HashSet<string>(StringComparer.Ordinal);
        var unknown = new List<string>();
        var reversalLines = new List<string>();
        var botCasts = new SortedDictionary<string, int>(StringComparer.Ordinal);
        var costs = new CastCostCheck();
        // Shared across games: each way to cast and each ability is tried least-used first.
        var usage = new AnswerUsage();
        // The fused cast is a required fact, and needs an artifact and an enchantment at once (CR 702.102).
        usage.WaitForFuse("Wear // Tear");
        var abilityPrompts = new SortedDictionary<string, SortedDictionary<string, int>>(StringComparer.Ordinal);
        void Count(string key) => census[key] = census.GetValueOrDefault(key) + 1;
        IEnumerable<string> Unseen() => seventyFive.Where(n => perCard[n].Uses == 0);
        IEnumerable<(string Fact, string[] Cards)> Missing() => Required[deck].Where(r => !facts.Contains(r.Fact));
        bool Done() => !Unseen().Any() && !Missing().Any();

        async Task Play(int seed, SessionTestHooks? hooks)
        {
            string? lastAction = null;
            // The top of the stack as last seen: an object resolving is off the stack, so a
            // prompt during its resolution (an opponent's edict asking you to pick) belongs to it.
            string? lastTop = null;
            string? modeChosenFor = null;
            string? abilityKey = null; // the ability the human activated, until the next priority prompt
            Guid? pendingCast = null;
            string? pendingHow = null;
            var reversals = new CastReversals();
            await FullGameRunner.PlayAsync(new LocalGameOptions("Scripted human", deck, botDeck, seed, MaxTurns: 20),
                new SimplePromptAnswerer(AnswerPolicy.Thorough, usage),
                answeredWithState: (prompt, command, state) =>
                {
                    var names = Names(state);
                    string Name(Guid id) => names.GetValueOrDefault(id, "?");
                    var me = prompt.PlayerId;
                    var model = PromptClassifier.Classify(prompt);
                    if (model is PriorityPrompt) abilityKey = null;
                    costs.Saw(prompt, command, state, Name);
                    if (model is UnknownPrompt) unknown.Add($"seed {seed}: {string.Join("/", prompt.ExpectedKinds)} {prompt.Label}");
                    Count($"prompt  {model.GetType().Name} [{string.Join("/", prompt.ExpectedKinds)}]");
                    foreach (var o in prompt.LegalActions?.CastOptions ?? [])
                        if (o.Kind != "Normal") Count($"offer   {o.Kind}: {Name(o.CardInstanceId)}");
                    if (prompt.ChoiceView is { } cv) Count($"choice  {cv.Kind} {cv.Min}-{cv.Max}: {prompt.Label}");
                    if (prompt.YesNoView is { } yn) Count($"yes/no  {yn.Question}");
                    if (prompt.Notice is { } notice)
                    {
                        Count($"notice  {notice}");
                        if (notice.StartsWith("Cannot cast", StringComparison.Ordinal)) facts.Add("notice: Cannot cast");
                    }
                    if (prompt.ManaPayment is { AutoPayAvailable: false } pay) Count($"mana    no auto-pay: {pay.SourceName} {pay.TotalCost}");
                    if (model is ChoicePrompt cp && cp.Options.Count > 0)
                        Count($"options {cp.Kind}: {string.Join(", ", cp.Options.Select(o => o.Kind).Distinct())}");

                    // The card a prompt belongs to: what is being paid for, else the top of the
                    // stack (the opponent's marked "bot's"), else the human's last action.
                    string? subject = null;
                    var top = state.Stack.Count > 0 ? state.Stack[^1] : null;
                    var topName = top is null ? null
                        : (top.ControllerId is { } tc && tc != me ? "bot's " : "")
                          + (top.SourceCardId is { } src && names.TryGetValue(src, out var n) ? n : top.Description);
                    if (topName != null) lastTop = topName;
                    else if (model is PriorityPrompt) lastTop = null;
                    if (!Unattributed.Contains(model.GetType()))
                    {
                        subject = prompt.CardNameView?.SourceCardName ?? prompt.ManaPayment?.SourceName
                            ?? topName ?? lastTop ?? lastAction;
                        var what = model switch
                        {
                            ChooseXPrompt x => $"X {x.Min}..{x.Max?.ToString() ?? "?"} \"{prompt.Label}\"",
                            ChoicePrompt c2 => $"{c2.Kind} \"{prompt.Label}\" [{string.Join(", ", c2.Options.Select(o => o.Kind).Distinct())}]",
                            _ => model.GetType().Name.Replace("Prompt", "", StringComparison.Ordinal),
                        };
                        if (subject != null)
                        {
                            var key = Canon(subject.StartsWith("bot's ", StringComparison.Ordinal) ? subject[6..] : subject);
                            var mine = !subject.StartsWith("bot's ", StringComparison.Ordinal);
                            if (perCard.TryGetValue(key, out var rec))
                                rec.Prompts[(mine ? "" : "vs bot's: ") + what] = rec.Prompts.GetValueOrDefault((mine ? "" : "vs bot's: ") + what) + 1;
                            else Count($"other   {subject}: {what}");
                        }
                        if (abilityKey != null)
                        {
                            var ap = abilityPrompts[abilityKey];
                            ap[what] = ap.GetValueOrDefault(what) + 1;
                        }
                        if (model is ChooseXPrompt) { facts.Add($"x: {(subject is null ? "?" : Canon(subject))}"); Count($"x       {subject}: \"{prompt.Label}\" min {prompt.MinX} max {prompt.MaxX?.ToString() ?? "none"}"); }
                        if (model is ChoicePrompt { Kind: "PickOne" or "PickN" } && subject?.StartsWith("bot's ", StringComparison.Ordinal) == true)
                            facts.Add($"pick: {subject}");
                        if (model is TargetsPrompt && modeChosenFor != null && modeChosenFor == subject) facts.Add($"modal targets: {subject}");
                    }

                    switch (command)
                    {
                        case CastSpellCommand c:
                            lastAction = Name(c.CardInstanceId);
                            Use(lastAction, $"cast ({c.CastOptionId?.Split(':')[0] ?? "normal"})");
                            (pendingCast, pendingHow) = (c.CardInstanceId, c.CastOptionId?.Split(':')[0] ?? "normal");
                            break;
                        case ChooseCardNameCommand name:
                            Count($"name    {subject}: {name.Name}");
                            break;
                        case ChooseXCommand x:
                            Count($"x chose {x.X} (engine max {prompt.MaxX?.ToString() ?? "none"}): {subject}");
                            break;
                        case PlayLandCommand l:
                            lastAction = Name(l.LandInstanceId);
                            Use(lastAction, "play");
                            break;
                        case ActivateAbilityCommand a:
                            lastAction = Name(a.PermanentInstanceId);
                            Use(lastAction, "ability");
                            Activated(new AbilityRefDto(a.PermanentInstanceId, a.AbilityId, "Activated"));
                            break;
                        case ActivateLoyaltyAbilityCommand a:
                            lastAction = Name(a.PermanentInstanceId);
                            Use(lastAction, "loyalty");
                            Activated(new AbilityRefDto(a.PermanentInstanceId, a.LoyaltyAbilityId, "Loyalty"));
                            break;
                        case ChooseModeCommand m:
                            modeChosenFor = subject;
                            facts.Add($"modes: {subject}");
                            Count($"mode    {subject}: {prompt.ModeOptions?.FirstOrDefault(o => o.Index == m.ModeIndex)?.Text ?? m.ModeIndex.ToString()}");
                            break;
                        case ChoiceCommand when prompt.ModeOptions is { Count: > 0 }:
                            modeChosenFor = subject;
                            facts.Add($"modes: {subject}");
                            break;
                    }


                    void Activated(AbilityRefDto a)
                    {
                        var k = AbilityNames.Key(state, a).Split('|');
                        abilityKey = $"{Canon(k[0])}|{k[1]}";
                        if (a.Kind == "Loyalty" && AbilityNames.Description(state, a) is { } desc) abilityKey += $" ({desc})";
                        facts.Add($"ability: {abilityKey}");
                        abilityPrompts.TryAdd(abilityKey, new SortedDictionary<string, int>(StringComparer.Ordinal));
                    }
                },
                hooks: hooks,
                reversals: reversals,
                onEvent: e =>
                {
                    if (e.Type == "SpellCastEvent" && pendingCast is { } pc && pendingHow is { } how && how != "normal"
                        && e.Payload.TryGetProperty("cardId", out var cid) && Guid.TryParse(cid.GetString(), out var castId) && castId == pc
                        && e.Payload.TryGetProperty("cardName", out var castName))
                    {
                        facts.Add($"cast {how}: {Canon(castName.GetString() ?? "?")}");
                        pendingCast = null;
                    }
                    if (e.Type == "SpellCastEvent" && e.Payload.TryGetProperty("cardName", out var cn) && cn.ValueKind == JsonValueKind.String
                        && e.Payload.TryGetProperty("controllerId", out var pid) && pid.GetString() is { } who && reversals.HumanId is { } h && !string.Equals(who, h.ToString(), StringComparison.OrdinalIgnoreCase))
                        botCasts[cn.GetString()!] = botCasts.GetValueOrDefault(cn.GetString()!) + 1;
                });
            reversalLines.Add($"seed {seed,3}{(hooks is null ? "" : " (75)")}: bot {reversals.Bot.Count}"
                + (reversals.Bot.Count > 0 ? $" [{string.Join(", ", reversals.Bot)}]" : "")
                + $", human {reversals.Human.Count}");
        }

        void Use(string card, string how)
        {
            if (!perCard.TryGetValue(Canon(card), out var rec)) return;
            rec.Uses++;
            rec.How[how] = rec.How.GetValueOrDefault(how) + 1;
        }

        for (var seed = 1; seed <= MainGames; seed++) await Play(seed, null);
        var variants = 0;
        for (; variants < MaxVariantGames && !Done(); variants++)
        {
            var seed = 101 + variants;
            var onlyFuse = !Unseen().Any() && Missing().All(r => r.Fact.StartsWith("cast fuse: ", StringComparison.Ordinal));
            await Play(seed, new SessionTestHooks(
                DeckCards: Seat.Cards(
                    onlyFuse
                        ? LandsAnd(deck, Missing().First().Cards[0])
                        : Variant(deck, Unseen().Concat(Missing().SelectMany(r => r.Cards)).Distinct().ToList(), copies: 3, seed),
                    onlyFuse && BotTargets[botDeck].Length > 0
                        ? LandsAnd(botDeck, BotTargets[botDeck])
                        : Variant(botDeck, [.. BotTargets[botDeck], .. BuiltInDecks.GetSideboardNames(botDeck).Distinct()], copies: 2, seed))));
        }

        output.WriteLine($"== {deck} (human) vs {botDeck} (bot): {MainGames} main-deck games, {variants} sideboard games");
        output.WriteLine("== census");
        foreach (var (key, n) in census) output.WriteLine($"{n,5}  {key}");
        output.WriteLine($"== the 75 of {deck}: uses | how | prompts it produced");
        foreach (var name in seventyFive)
        {
            var r = perCard[name];
            var where = main.Contains(name) ? (side.Contains(name) ? "main+side" : "main") : "side";
            output.WriteLine($"CARD {name} ({where}) | {r.Uses} | {string.Join(", ", r.How.Select(h => $"{h.Key} x{h.Value}"))} | "
                + string.Join("; ", r.Prompts.Select(p => $"{p.Key} x{p.Value}")));
        }
        output.WriteLine($"== the bot's casts ({botDeck})");
        foreach (var (name, n) in botCasts) output.WriteLine($"{n,5}  {name}");
        output.WriteLine("== the human's abilities: prompts each produced");
        foreach (var (key, prompts) in abilityPrompts)
            output.WriteLine($"ABILITY {key} | {string.Join("; ", prompts.Select(p => $"{p.Key} x{p.Value}"))}");
        foreach (var gap in EngineGaps[deck]) output.WriteLine($"ENGINE GAP {gap}: {(facts.Contains(gap) ? "reached" : "not reached")}");
        output.WriteLine("== facts");
        foreach (var f in facts.Order(StringComparer.Ordinal)) output.WriteLine($"FACT {f}");
        output.WriteLine($"== cast option cost = mana prompt cost (engine #3833): {costs.Matches.Values.Sum()} agree, {costs.Taxed} taxed, {costs.Mismatches.Count} differ");
        foreach (var m in costs.Mismatches) output.WriteLine($"COST MISMATCH {m}");
        foreach (var (pair, n) in costs.Matches) output.WriteLine($"COST {n,4}  {pair}");
        output.WriteLine("== the bot's reversed casts per game");
        foreach (var line in reversalLines) output.WriteLine($"REVERSALS {line}");

        unknown.Should().BeEmpty("every prompt the decks reach must be one the client can show");
        costs.Mismatches.Should().BeEmpty("the cost a cast option shows is what its mana prompt asks (engine #3833)");
        Unseen().Should().BeEmpty("every card of the 75 must be cast or played in a real game");
        EngineGaps[deck].Where(facts.Contains).Should().BeEmpty("a gap reached is fixed: move it to Required");
        Missing().Select(r => r.Fact).Should().BeEmpty("these mechanics must be reached in a real game, not inferred");
    }

    private sealed class CardRecord
    {
        public int Uses;
        public SortedDictionary<string, int> How { get; } = new(StringComparer.Ordinal);
        public SortedDictionary<string, int> Prompts { get; } = new(StringComparer.Ordinal);
    }

    /// <summary>A 60-card list: the deck's lands, then <paramref name="first"/> (each name
    /// <paramref name="copies"/> times, lands skipped), then the main deck's other spells in a seeded
    /// order, at most four of a name.</summary>
    private static List<string> Variant(string deck, IReadOnlyList<string> first, int copies, int seed)
    {
        var main = BuiltInDecks.GetCardNames(deck);
        var lands = main.Where(IsLand).ToList();
        var spells = new List<string>();
        int Have(string n) => spells.Count(s => s == n);
        var slots = 60 - lands.Count;
        foreach (var name in first.Where(n => !IsLand(n)))
            for (var i = 0; i < copies && spells.Count < slots; i++) spells.Add(name);
        var rng = new Random(seed);
        foreach (var name in main.Where(n => !IsLand(n)).OrderBy(_ => rng.Next()))
            if (spells.Count < slots && Have(name) < 4) spells.Add(name);
        return [.. lands, .. spells];
    }

    /// <summary>A 60-card list of the deck's lands and the given spells. For the human, one spell: with
    /// nothing else to spend mana on, a fused cast has its mana when the bot has both targets.</summary>
    private static List<string> LandsAnd(string deck, params string[] spells)
    {
        var lands = BuiltInDecks.GetCardNames(deck).Where(IsLand).ToList();
        return [.. lands, .. Enumerable.Range(0, 60 - lands.Count).Select(i => spells[i % spells.Length])];
    }

    private static bool IsLand(string name) =>
        CardPool.Value.GetByName(name)?.TypeLine.Contains("Land", StringComparison.Ordinal) == true;

    // Instance id to name for every card the state shows (any zone, nested or not).
    private static Dictionary<Guid, string> Names(GameStateDto state)
    {
        var map = new Dictionary<Guid, string>();
        void Walk(JsonElement e)
        {
            if (e.ValueKind == JsonValueKind.Object)
            {
                if (e.TryGetProperty("instanceId", out var id) && id.TryGetGuid(out var g) && g != Guid.Empty
                    && e.TryGetProperty("name", out var n) && n.ValueKind == JsonValueKind.String)
                    map.TryAdd(g, n.GetString()!);
                foreach (var p in e.EnumerateObject()) Walk(p.Value);
            }
            else if (e.ValueKind == JsonValueKind.Array)
                foreach (var x in e.EnumerateArray()) Walk(x);
        }
        Walk(JsonSerializer.SerializeToElement(state, new JsonSerializerOptions(JsonSerializerDefaults.Web)));
        return map;
    }
}
