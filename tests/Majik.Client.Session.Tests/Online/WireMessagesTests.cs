using System.Text;
using System.Text.Json;
using Majik.Client.Session.Online;
using Majik.Core.Api.Commands;
using Majik.Core.Api.Dtos;

namespace Majik.Client.Session.Tests.Online;

public sealed class WireMessagesTests
{
    private static readonly Guid Alice = Guid.Parse("11111111-1111-1111-1111-111111111111");

    public static TheoryData<string, WireMessage> Samples()
    {
        using var doc = JsonDocument.Parse("""{"turn":3,"names":["Lightning Bolt"]}""");
        var evt = new EventDto(Guid.NewGuid(), "TurnStartedEvent", new DateTime(2026, 12, 3, 0, 0, 0, DateTimeKind.Utc), doc.RootElement.Clone(), 42);
        return new TheoryData<string, WireMessage>
        {
            { "hello", new Hello(1, "0.1.0+abc", "0123456789abcdef", "K7FQ2M", "Sam", "Burn") },
            { "welcome", new Welcome(Alice, "Brett", "Yawgmoth", "token", "legacy") },
            { "refused", new Refused(RefusalReason.WrongCode, "That invite code is not right.") },
            { "batch", new Batch(7, [new WireEvent(evt), new WireEnded(GameOutcome.Won, Alice, null)], null) },
            { "submit", new Submit(Guid.NewGuid(), new PassPriorityCommand { PlayerId = Alice }) },
            { "result", new Result(Guid.NewGuid(), false, "Not your priority.") },
            { "concede", new Concede() },
            { "ping", new Ping() },
            { "bye", new Bye(ByeReason.HostQuit) },
            { "resume", new Resume("token", 12) },
            { "resumed", new Resumed(13) },
        };
    }

    [Theory]
    [MemberData(nameof(Samples))]
    public void EveryMessageType_RoundTrips(string type, WireMessage message)
    {
        var bytes = WireJson.Serialize(message);
        Encoding.UTF8.GetString(bytes).Should().Contain($"\"$type\":\"{type}\"");

        var back = WireJson.Deserialize(bytes);

        back.Should().BeOfType(message.GetType());
        WireJson.Serialize(back).Should().Equal(bytes);
    }

    [Fact]
    public void SessionMessages_ConvertBothWays()
    {
        var ended = new EndedMessage(GameOutcome.Faulted, null, "The connection to the host was lost.");
        WireSessionMessage.From(ended).ToSession().Should().Be(ended);
    }

    [Fact]
    public void DamageDivision_RoundTripsTheChooserReasonAndAllocationIds()
    {
        var player = Guid.NewGuid();
        var blocker = Guid.NewGuid();
        var prompt = new PromptDto(Guid.NewGuid(), Alice, [nameof(ChooseDamageDivisionCommand)],
            Label: "Revise damage", DamageDivisionView: new DamageDivisionViewDto("Attacker", 2,
                [new DamageDivisionTargetDto(player, "Defender", SuggestedAmount: 0),
                 new DamageDivisionTargetDto(blocker, "Blocker", SuggestedAmount: 2)], Combat: true, MinimumPerTarget: 0),
            Notice: "Assign lethal damage first.");
        var batch = new Batch(1, [new WirePrompt(prompt)], null);
        var restored = ((WirePrompt)((Batch)WireJson.Deserialize(WireJson.Serialize(batch))).Messages.Single()).Prompt;
        restored.Should().BeEquivalentTo(prompt);

        var command = new ChooseDamageDivisionCommand([new(blocker, 2), new(player, 0)]) { PlayerId = Alice };
        var sent = new Submit(Guid.NewGuid(), command);
        ((Submit)WireJson.Deserialize(WireJson.Serialize(sent))).Command.Should().BeEquivalentTo(command);
    }

    // CR 601.2h: an online seat decides whether to ask, and says what is counted, from these fields.
    [Fact]
    public void APaymentPrompt_RoundTripsWhatTheSpellCounts()
    {
        var prompt = new PromptDto(Guid.NewGuid(), Alice, [nameof(ChooseManaCommand)],
            ManaPayment: new ManaPaymentViewDto(null, Guid.NewGuid(), "Spell", "{3}", "{0}", AutoPayAvailable: true, PayableSources: [])
            {
                Preference = new PaymentPreferenceDto("Amounts", "Red", 1, 2, 1, null) { Amounts = ["{R}{R}", "{G}{G}"] },
            });
        var batch = new Batch(1, [new WirePrompt(prompt)], null);

        var restored = ((WirePrompt)((Batch)WireJson.Deserialize(WireJson.Serialize(batch))).Messages.Single()).Prompt;

        restored.Should().BeEquivalentTo(prompt);
    }

    [Theory]
    [InlineData("""{"$type":"evil"}""")]
    [InlineData("""{"Protocol":1}""")]
    [InlineData("""{"$type":"ping"} {"$type":"ping"}""")]
    [InlineData("""{"$type":"ping",}""")]
    [InlineData("null")]
    [InlineData("")]
    [InlineData("\u0001\u0002")]
    public void Malformed_IsAProtocolError(string json)
    {
        var act = () => WireJson.Deserialize(Encoding.UTF8.GetBytes(json));
        act.Should().Throw<ProtocolException>();
    }

    [Fact]
    public void TooDeep_IsAProtocolError()
    {
        var deep = new string('[', 65) + new string(']', 65);
        var json = "{\"$type\":\"submit\",\"Id\":\"" + Guid.NewGuid() + "\",\"Command\":{\"$type\":\"pass\",\"Extra\":" + deep + "}}";
        var act = () => WireJson.Deserialize(Encoding.UTF8.GetBytes(json));
        act.Should().Throw<ProtocolException>();
    }
}
