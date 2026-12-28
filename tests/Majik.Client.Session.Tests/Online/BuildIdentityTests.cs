using System.Security.Cryptography;
using System.Text;
using Majik.Bot;
using Majik.Client.Session.Online;
using Majik.Core.Api;

namespace Majik.Client.Session.Tests.Online;

public sealed class BuildIdentityTests
{
    [Fact]
    public void Fingerprint_IsStableAndChangesWithTheEngineIdentity()
    {
        var botId = Guid.Parse("a96ba284-e008-4c52-8b04-643d82be1f66");
        var sessionId = Guid.Parse("3f4db171-09c5-4f70-b95f-2d720863a48c");
        var fingerprint = BuildIdentity.Fingerprint("engine-a", botId, sessionId);

        Assert.Matches("^[0-9a-f]{16}$", fingerprint);
        Assert.Equal(fingerprint, BuildIdentity.Fingerprint("engine-a", botId, sessionId));
        Assert.NotEqual(fingerprint, BuildIdentity.Fingerprint("engine-b", botId, sessionId));
    }

    [Fact]
    public void CardPool_UsesTheCompleteEngineIdentity()
    {
        var botId = typeof(BotPlayerAgent).Module.ModuleVersionId;
        var sessionId = typeof(BuildIdentity).Module.ModuleVersionId;
        var ids = $"{GameSnapshot.CurrentEngineBuildId}|{botId:N}|{sessionId:N}";
        var expected = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(ids)))[..16].ToLowerInvariant();

        Assert.Equal(expected, BuildIdentity.CardPool);
    }
}
