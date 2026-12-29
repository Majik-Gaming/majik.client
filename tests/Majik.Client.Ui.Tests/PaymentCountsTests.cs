using Majik.Client.Presentation.Prompts;
using Majik.Client.Ui.Interaction;
using Majik.Core.Api.Commands;
using Majik.Core.Api.Dtos;

namespace Majik.Client.Ui.Tests;

public sealed class PaymentCountsTests
{
    [Theory]
    [InlineData("Colors")]
    [InlineData("OfColor")]
    [InlineData("MostOfAColor")]
    [InlineData("Treasure")]
    [InlineData("Amounts")]
    public void EachMeasure_AsksExceptForASettledPrintedThreshold(string measure)
    {
        var preference = new PaymentPreferenceDto(measure, "Red", null, null, 2, 2);
        Pays(preference).Should().BeFalse("there is no printed threshold");
        Pays(preference with { AtLeast = 2 }).Should().BeTrue("the proposal meets the minimum");
        Pays(preference with { AtLeast = 3 }).Should().BeTrue("even the best falls short");
        Pays(preference with { AtLeast = 3, Best = 3 }).Should().BeFalse("the proposal falls short of an attainable minimum");
        Pays(preference with { AtMost = 2 }).Should().BeTrue("the proposal meets the maximum");
        Pays(preference with { AtMost = 1 }).Should().BeTrue("even the best exceeds the maximum");
        Pays(preference with { AtMost = 1, Best = 1 }).Should().BeFalse("the proposal exceeds an attainable maximum");
        Pays(preference with { Best = null }).Should().BeFalse("the best is unknown");
        Pays(preference with { AtLeast = 2, Best = null }).Should().BeFalse("the best is unknown even with a minimum");
        Pays(preference with { AtMost = 2, Best = null }).Should().BeFalse("the best is unknown even with a maximum");
    }

    [Fact]
    public void OrdinaryPayments_KeepTheExistingGates()
    {
        var prompt = Prompt(null);
        ManaPick.PaysImmediately(prompt, enabled: true, scripted: false).Should().BeTrue();
        ManaPick.PaysImmediately(prompt, enabled: false, scripted: false).Should().BeFalse();
        ManaPick.PaysImmediately(prompt, enabled: true, scripted: true).Should().BeFalse();
        ManaPick.PaysImmediately(Prompt(null, autoPayAvailable: false), enabled: true, scripted: false).Should().BeFalse();
        ManaPick.PaysImmediately(Prompt(null, phyrexian: ["{B/P}"]), enabled: true, scripted: false).Should().BeFalse();
    }

    [Theory]
    [InlineData("Colors", null, null, null, 3, "Counts the colors of mana you spend. Automatic payment gives 3.")]
    [InlineData("OfColor", "Red", 3, null, 2, "Needs 3 {R}. Automatic payment gives 2 of 3.")]
    [InlineData("MostOfAColor", null, 3, null, 2, "Needs 3 mana of one color. Automatic payment gives 2 of 3.")]
    [InlineData("Colors", null, null, 1, 2, "At most one color. Automatic payment spends 2.")]
    [InlineData("Treasure", null, 1, null, 1, "Needs 1 mana from Treasures. Automatic payment gives 1.")]
    [InlineData("OfColor", "Red", 3, null, 4, "Needs 3 {R}. Automatic payment gives 4.")]
    [InlineData("Amounts", null, null, null, 1, "Counts mana amounts you meet ({R}{R}, {G}{G}). Automatic payment gives 1.")]
    [InlineData("Amounts", null, null, null, null, "Counts mana amounts you meet ({R}{R}, {G}{G}).")]
    public void Wording_UsesTheEnginesMeasureThresholdAndProposal(
        string measure, string? color, int? min, int? max, int? proposed, string copy)
    {
        var preference = new PaymentPreferenceDto(measure, color, min, max, proposed, null)
        {
            Amounts = measure == "Amounts" ? ["{R}{R}", "{G}{G}"] : null,
        };
        ManaPick.PreferenceLine(preference).Should().Be(copy);
    }

    // CR 601.2g: only when the engine names no source and nothing remains.
    [Theory]
    [InlineData(true, "{0}", 0, true)]
    [InlineData(true, "{1}", 0, false)]
    [InlineData(true, "{0}", 1, false)]
    [InlineData(false, "{0}", 0, false)]
    public void FloatingPaysAll_IsTheEnginesEmptyListWithNothingRemaining(bool autoPay, string remaining, int sources, bool expected)
    {
        var prompt = new PayManaPrompt(Make.Dto(nameof(ChooseManaCommand)) with
        {
            ManaPayment = new(null, Guid.Empty, "", "{3}", remaining, autoPay,
                PayableSources: [.. Enumerable.Repeat(new ManaSourceOptionDto(Guid.Empty, "Swamp", ["{B}"], false, null), sources)]),
        }, CanCancel: true);
        prompt.FloatingPaysAll.Should().Be(expected);
    }

    private static bool Pays(PaymentPreferenceDto preference) =>
        ManaPick.PaysImmediately(Prompt(preference), enabled: true, scripted: false);

    private static PayManaPrompt Prompt(PaymentPreferenceDto? preference, bool autoPayAvailable = true,
        IReadOnlyList<string>? phyrexian = null) =>
        new(Make.Dto(nameof(ChooseManaCommand)) with
        {
            ManaPayment = new(null, Guid.Empty, "", "{3}", "{3}", autoPayAvailable, PhyrexianPips: phyrexian)
            {
                Preference = preference,
            },
        }, CanCancel: true);
}
