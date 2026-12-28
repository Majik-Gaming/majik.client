using Majik.Client.Presentation.Cards;
using Majik.Client.Ui.Board;
using Majik.Client.Ui.Interaction;

namespace Majik.Client.Ui.Tests;

public sealed class CardNameSearchTests
{
    [Fact]
    public void SearchUsesTheEnginesNonlandFilterAndExplainsAnExactLand()
    {
        var restricted = CardNameSearch.Run("island", nonlandOnly: true);
        restricted.Names.Should().NotContain("Island");
        restricted.Message.Should().Be("Island is a land. Choose a nonland card name.");
        restricted.FirstChoice.Should().BeNull();
        CardNameSearch.Run("island", nonlandOnly: false).FirstChoice.Should().Be("Island");

        var missing = CardNameSearch.Run("no such card 12345", nonlandOnly: true);
        missing.Names.Should().BeEmpty();
        missing.Message.Should().Be("No card has that name.");
    }

    [Theory]
    [InlineData("Wear", "{1}{R}", null, null)]
    [InlineData("Tear", "{W}", null, null)]
    [InlineData("Delver of Secrets", "{U}", "Delver of Secrets", "1/1")]
    [InlineData("Insectile Aberration", "", "Insectile Aberration", "3/2")]
    public void BothFacesAreSearchableAndThePreviewUsesTheNamedFace(string name, string cost, string? image, string? powerToughness)
    {
        CardNameSearch.Run(name, nonlandOnly: false).FirstChoice.Should().Be(name);
        var preview = CardFace.ForChosenName(name, CardInfoService.Shared);
        preview.Name.Should().Be(name);
        preview.ManaCost.Should().Be(cost);
        preview.ImageName.Should().Be(image);
        preview.PowerToughness.Should().Be(powerToughness);
    }
}
