using FluentAssertions;
using Majik.Client.Session.Scripting;
using Xunit;

namespace Majik.Client.Session.Tests;

/// <summary>The scripted start of the attack scenarios, which otherwise run only with Godot.</summary>
public class AttackTablePositionTests
{
    [Fact]
    public async Task StartsAFourSeatGame()
    {
        var (session, _) = AttackTablePosition.Start(1);
        await using (session)
            session.Should().NotBeNull();
    }
}
