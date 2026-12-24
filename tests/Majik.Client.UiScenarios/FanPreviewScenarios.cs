using Majik.Client.UiScenarios.Driver;
using Xunit.Abstractions;

namespace Majik.Client.UiScenarios;

/// <summary>
/// Every card of the gallery's fan boards, hovered at each window size, answers. The fan places its
/// preview from the preview's frame height, so a preview whose fit follows the scale it is drawn at
/// can flip between two sizes without end; the client then never answers again, and the request
/// fails by its time limit.
/// </summary>
public sealed class FanPreviewScenarios(ClientProcess client, ITestOutputHelper output) : ScenarioTest(client, output)
{
    private static readonly string[] FanBoards =
    [
        "35-fan-search-narrow", "35b-fan-search-any-card", "35d-fan-search-nothing", "35e-fan-search-sixty-cards-end",
        "35f-fan-search-three-cards", "42l-target-in-their-graveyard", "42m-browse-their-graveyard",
        "42p-target-two-graveyards", "42q-choose-two-from-graveyard", "42r-target-board-or-graveyard",
    ];

    [UiScenarioTheory]
    [InlineData("1280x720")]
    [InlineData("1440x900")]
    [InlineData("1920x1080")]
    [InlineData("2560x1440")]
    public void EveryFanCard_Hovered_Answers(string size)
    {
        foreach (var board in FanBoards)
        {
            using var app = Launch(new() { Board = board, Size = size, Headless = true });
            var cards = (int)app.Call("fan")["cards"]!;
            cards.Should().BePositive($"{board} shows a fan");
            var names = new HashSet<string>(StringComparer.Ordinal);
            for (var i = 0; i < cards; i++)
            {
                app.Fan.At(i).Hover();
                // The preview is fitted after the hover's own reply: the next request is the one
                // that goes unanswered if it never settles.
                if (app.State.Preview is { } name && names.Add(name)) app.Layout.ShouldBeClean();
            }
            names.Should().NotBeEmpty($"{board}: hovering shows the preview");
        }
    }
}
