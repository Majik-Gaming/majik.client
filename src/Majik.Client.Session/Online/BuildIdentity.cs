using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using Majik.Core.Api;

namespace Majik.Client.Session.Online;

/// <summary>
/// Online play compares the client build and a fingerprint of the engine, card data, bot and
/// session layer, made from the id the compiler gives each assembly. Two players of one release
/// have the same files and match. The path a file was built in is part of its id, so two builds of
/// the same source in different folders do not match.
/// </summary>
public static class BuildIdentity
{
    /// <summary>The client's informational version, with a commit suffix in stamped builds.</summary>
    public static string BuildId { get; } =
        typeof(BuildIdentity).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
        ?? typeof(BuildIdentity).Assembly.GetName().Version?.ToString() ?? "unknown";

    /// <summary>The first 16 hex characters of a SHA-256 over the engine's build identity
    /// and the bot and session module version IDs.</summary>
    public static string CardPool { get; } = Fingerprint(
        GameSnapshot.CurrentEngineBuildId,
        typeof(Majik.Bot.BotPlayerAgent).Module.ModuleVersionId,
        typeof(BuildIdentity).Module.ModuleVersionId);

    /// <summary>"0.1.0+9bb879a" from "0.1.0+9bb879afd6f7...": for messages.</summary>
    public static string Short(string buildId)
    {
        var plus = buildId.IndexOf('+');
        return plus < 0 || buildId.Length <= plus + 8 ? buildId : buildId[..(plus + 8)];
    }

    internal static string Fingerprint(string engineBuildId, Guid botId, Guid sessionId)
    {
        var ids = $"{engineBuildId}|{botId:N}|{sessionId:N}";
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(ids)))[..16].ToLowerInvariant();
    }
}
