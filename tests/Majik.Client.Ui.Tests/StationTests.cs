using FluentAssertions;
using Majik.Client.Presentation.Cards;
using Majik.Client.Presentation.Match;
using Majik.Client.Presentation.Prompts;
using Majik.Client.Ui.Board;
using Majik.Client.Ui.Interaction;
using Majik.Core.Api.Commands;
using Majik.Core.Api.Dtos;
using Xunit;

namespace Majik.Client.Ui.Tests;

/// <summary>Station cards (CR 702.184, 721): the Station row, the rows under a symbol, the levels of a
/// permanent's charge counters and the box beside the creature symbol. Printed text is the pool's.</summary>
public sealed class StationTests
{
    private const string Frigate = "Lumen-Class Frigate";   // 2+, 12+ (creature 3/5)
    private const string Sawship = "Galvanizing Sawship";   // one symbol: 3+ (creature 6/5)
    private const string Hearthhull = "Hearthhull, the Worldseed"; // activated at 2+, creature at 8+
    private const string Adagia = "Adagia, Windswept Bastion"; // a Planet: activated at 12+
    private const string Elevator = "The Eternity Elevator";   // no creature: no power or toughness

    private static readonly ICardInfoService Pool = CardInfoService.Shared;

    private static string Oracle(string name) => Pool.Get(name)!.OracleText;

    private static CardView Ship(string name, int charge = 0, bool onBattlefield = true, int? power = null, int? toughness = null) =>
        Make.Card(name, land: false, power: power, toughness: toughness,
            counters: charge > 0 ? new() { ["Charge"] = charge } : null) with { OnBattlefield = onBattlefield };

    private static PriorityPrompt Prompt(AbilityRefDto[] offered, UnavailableAbilityDto[]? unavailable = null) =>
        (PriorityPrompt)PromptClassifier.Classify(Make.Dto(nameof(PassPriorityCommand)) with
        {
            LegalActions = new LegalActionsDto([], [], offered, [], unavailable),
        });

    [Theory]
    [InlineData(Frigate)]
    [InlineData(Sawship)]
    [InlineData(Adagia)]
    public void TheStationRow_SaysWhatItCostsAndDoes(string name)
    {
        // The engine names the ability "Station": no colon and no printed cost to match by position.
        var station = Guid.NewGuid();
        var card = Ship(name) with { Abilities = [new AbilityDto("Activated", "Station", station)] };

        var rows = AbilityMenu.For(Prompt([new AbilityRefDto(card.InstanceId, station, "Activated")]), card, Oracle(name));

        rows.Should().ContainSingle().Which.Should().Match<AbilityMenuRow>(r =>
            r.Cost == "Tap another creature" && r.Text == "Station: put charge counters equal to its power" && r.Enabled);
    }

    [Fact]
    public void TheStationRow_GreyedWithTheEnginesReason()
    {
        var station = Guid.NewGuid();
        var card = Ship(Frigate) with { Abilities = [new AbilityDto("Activated", "Station", station)] };

        var rows = AbilityMenu.For(Prompt([], [new UnavailableAbilityDto(card.InstanceId, station, "Activated", "No creature to tap")]),
            card, Oracle(Frigate));

        rows.Should().ContainSingle().Which.Should().Match<AbilityMenuRow>(r => !r.Enabled && r.Reason == "No creature to tap");
    }

    /// <summary>The engine gives an ability under a symbol its own text (and, today, marks it added by the card itself,
    /// which the row then says).</summary>
    [Theory]
    [InlineData(Adagia, false)]
    [InlineData(Adagia, true)]
    [InlineData(Hearthhull, false)]
    public void AnUnlockedActivatedAbility_ReadsAsPrintedBesideTheStationRow(string name, bool added)
    {
        var printed = Oracle(name).Split('\n').Single(l => System.Text.RegularExpressions.Regex.IsMatch(l, @"^\d+\+ \| .*:"));
        var text = printed[(printed.IndexOf('|') + 2)..];
        var (station, unlocked) = (Guid.NewGuid(), Guid.NewGuid());
        var card = Ship(name, charge: 12) with
        {
            Abilities =
            [
                new AbilityDto("Activated", "Station", station),
                new AbilityDto("Activated", text, unlocked, Text: text, Added: added, AddedByCardName: added ? name : null),
            ],
        };
        var prompt = Prompt([new AbilityRefDto(card.InstanceId, station, "Activated"), new AbilityRefDto(card.InstanceId, unlocked, "Activated")]);

        var rows = AbilityMenu.For(prompt, card, Oracle(name));

        var (cost, effect) = AbilityMenu.Split(text);
        rows.Select(r => (r.Cost, r.Text)).Should().BeEquivalentTo(
            [("Tap another creature", "Station: put charge counters equal to its power"), (AbilityMenu.ShortCost(cost, name), effect)]);
    }

    [Theory]
    [InlineData(Frigate, 0, "2+ · 12+")]
    [InlineData(Frigate, 1, "2+ · 12+")]
    [InlineData(Frigate, 2, "✓2+ · 12+")]
    [InlineData(Frigate, 11, "✓2+ · 12+")]
    [InlineData(Frigate, 12, "✓2+ · ✓12+")]
    [InlineData(Sawship, 2, "3+")]
    [InlineData(Sawship, 3, "✓3+")]
    [InlineData(Adagia, 12, "✓12+")]
    public void APermanentsBadge_HasItsChargeAndEveryLevel_ReachedOnesTicked(string name, int charge, string levels)
    {
        var face = CardFace.From(Ship(name, charge), Pool);

        face.StationLevels.Should().Be(levels);
        face.Counters.Should().Be(charge > 0 ? $"Charge ×{charge}" : null);
    }

    [Fact]
    public void TheEnlargedCard_SaysInWordsWhichLevelsAreReached()
    {
        CardFace.From(Ship(Frigate, charge: 2), Pool).StateNote.Should().Contain("Station: 2+ reached, 12+ not reached yet");
        CardFace.From(Ship(Frigate, charge: 0), Pool).StateNote.Should().Contain("Station: 2+ and 12+ not reached yet");
        CardFace.From(Ship(Frigate, charge: 12), Pool).StateNote.Should().Contain("Station: 2+ and 12+ reached");
    }

    [Fact]
    public void PowerAndToughness_ShowOnlyWhileTheShipIsACreature()
    {
        CardFace.From(Ship(Frigate, charge: 11), Pool).PowerToughness.Should().BeNull();
        CardFace.From(Ship(Frigate, charge: 12, power: 3, toughness: 5), Pool).PowerToughness.Should().Be("3/5");
    }

    [Theory]
    [InlineData(Frigate)]
    [InlineData(Sawship)]
    public void OffTheBattlefield_ThereIsNoPlaqueAndNoLevels_AndTheBoxIsOnItsSymbolsLine(string name)
    {
        var info = Pool.Get(name)!;
        var box = $"{info.Power}/{info.Toughness}";
        var symbol = name == Frigate ? "12+" : "3+";

        foreach (var face in new[] { CardFace.From(Ship(name, onBattlefield: false), Pool), CardFace.FromName(name, Pool) })
        {
            face.PowerToughness.Should().BeNull();
            face.StationLevels.Should().BeNull();
            face.Counters.Should().BeNull();
            face.RulesText.Split('\n').Should().ContainSingle(l => l.StartsWith($"{symbol} | {box} · ", StringComparison.Ordinal));
        }
    }

    [Fact]
    public void AShipWithNoPowerAndAPlanet_KeepTheirPrintedText()
    {
        foreach (var name in new[] { Elevator, Adagia })
        {
            var face = CardFace.FromName(name, Pool);
            face.RulesText.Should().Be(Oracle(name));
            face.PowerToughness.Should().BeNull();
        }
    }

    [Fact]
    public void ASnapshotThatSaysItsPowerAndToughness_StillShowsThem()
    {
        CardFace.FromName(Frigate, Pool, 4, 6).PowerToughness.Should().Be("4/6");
    }

    [Fact]
    public void AFaceDownShip_ShowsNoLevels()
    {
        var card = Ship(Frigate, charge: 3) with { IsFaceDown = true };

        CardFace.From(card, Pool).StationLevels.Should().BeNull();
    }

    [Theory]
    [InlineData("Station\n8+ | Flying", "8+")]
    [InlineData("Station (It's an artifact creature at 8+.)\n2+ | Draw.\n8+ | Flying", "2+ · 8+")]
    public void TheBoxIsOnTheSymbolTheReminderNames_OrOnTheOnlyOne(string text, string levels)
    {
        var station = StationCard.Of(text)!;

        station.Levels(0).Should().Be(levels);
        station.WithBox("3/4").Split('\n').Single(l => l.Contains("3/4", StringComparison.Ordinal))
            .Should().Be("8+ | 3/4 · Flying");
    }

    [Theory]
    [InlineData("Flying")]
    [InlineData("This creature stations Spacecraft as though its power were 4 greater.")]
    public void OtherCards_AreNotStationCards(string text) => StationCard.Of(text).Should().BeNull();
}
