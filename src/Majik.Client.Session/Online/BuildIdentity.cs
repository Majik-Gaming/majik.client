using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using Majik.Core.Api;

namespace Majik.Client.Session.Online;

/// <summary>
/// What two clients must share to play: the client build and the exact engine, rules and card
/// pool. Builds are deterministic, so an assembly's module version id changes exactly when its
/// code or embedded resources (the card pool, the card definitions) change.
/// </summary>
public static class BuildIdentity
{
    /// <summary>The client's informational version, with a commit suffix in stamped builds.</summary>
    public static string BuildId { get; } =
        typeof(BuildIdentity).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
        ?? typeof(BuildIdentity).Assembly.GetName().Version?.ToString() ?? "unknown";

    /// <summary>A fingerprint of the engine and its card data, the bot and this session layer
    /// (first 16 hex characters of a SHA-256 over their module version ids).</summary>
    public static string CardPool { get; } = Fingerprint(
        GameSnapshot.CurrentEngineBuildId,
        typeof(Majik.Bot.BotPlayerAgent).Module.ModuleVersionId.ToString("N"),
        typeof(BuildIdentity).Module.ModuleVersionId.ToString("N"));

    /// <summary>"0.1.0+9bb879a" from "0.1.0+9bb879afd6f7...": for messages.</summary>
    public static string Short(string buildId)
    {
        var plus = buildId.IndexOf('+');
        return plus < 0 || buildId.Length <= plus + 8 ? buildId : buildId[..(plus + 8)];
    }

    private static string Fingerprint(params string[] moduleIds)
    {
        var ids = string.Join("|", moduleIds);
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(ids)))[..16].ToLowerInvariant();
    }
}
