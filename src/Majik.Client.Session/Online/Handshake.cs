using System.Threading.Channels;

namespace Majik.Client.Session.Online;

/// <summary>The host turned the guest away; <see cref="Exception.Message"/> is the text to show.</summary>
public sealed class OnlineRefusedException(RefusalReason reason, string text) : Exception(text)
{
    public RefusalReason Reason { get; } = reason;
}

/// <summary>The guest could not reach or keep the host; <see cref="Exception.Message"/> is the text to show.</summary>
public sealed class OnlineConnectException(string text, Exception? inner = null) : Exception(text, inner);

/// <summary>The opening exchange: the guest's <see cref="Hello"/> (or, mid-game, its
/// <see cref="Resume"/>) and the host's <see cref="Welcome"/> or <see cref="Refused"/>.</summary>
public static class Handshake
{
    public static string RefusalText(RefusalReason reason, string hostBuildId = "") => reason switch
    {
        RefusalReason.WrongCode => "That invite code is not right. Ask your friend for the invite again.",
        RefusalReason.VersionMismatch => $"You and your friend have different versions of Majik. Both of you need {BuildIdentity.Short(hostBuildId)}.",
        RefusalReason.UnknownDeck => "The host does not have that deck.",
        RefusalReason.GameFull => "That game already has two players.",
        RefusalReason.BadName => "Choose a name of 1 to 24 letters.",
        RefusalReason.BadToken => "That game no longer knows you. Ask your friend for a new invite.",
        RefusalReason.GameOver => "That game is over.",
        _ => "The host could not read what this computer sent.",
    };

    /// <summary>A name as the host keeps it: trimmed; null when empty, over 24 characters or
    /// holding a control character.</summary>
    public static string? CleanName(string? name)
    {
        var n = (name ?? "").Trim();
        return n.Length is >= 1 and <= 24 && !n.Any(char.IsControl) ? n : null;
    }

    /// <summary>The host's checks of a hello, in order; null when it may join.</summary>
    public static Refused? Check(Hello hello, string code, bool full, string buildId, string cardPool, IEnumerable<string> decks,
        MatchFormat format)
    {
        Refused R(RefusalReason r) => new(r, RefusalText(r, buildId));
        // The code first: a peer without it learns nothing, not even the host's version.
        if (!JoinCode.Matches(code, hello.JoinCode)) return R(RefusalReason.WrongCode);
        if (hello.Protocol != WireConstants.ProtocolVersion || hello.BuildId != buildId) return R(RefusalReason.VersionMismatch);
        // The same version with another engine or card data: naming the version would help nobody.
        if (hello.CardPool != cardPool)
            return new Refused(RefusalReason.VersionMismatch,
                $"You and your friend both have Majik {BuildIdentity.Short(buildId)}, but the files differ. Both of you should install the same download again.");
        if (full) return R(RefusalReason.GameFull);
        if (CleanName(hello.Name) == null) return R(RefusalReason.BadName);
        if (!decks.Contains(hello.Deck, StringComparer.Ordinal)) return R(RefusalReason.UnknownDeck);
        // #183: the guest's deck in the host's format, the engine's reasons with it.
        if (DeckLegality.OfBuiltIn(hello.Deck, format) is { Count: > 0 } problems)
            return new Refused(RefusalReason.IllegalDeck,
                $"The host's game is {format.Name}, and your {BuiltInDecks.Label(hello.Deck)} deck can't be played in it:\n{string.Join('\n', problems)}");
        return null;
    }

    /// <summary>Host: the peer's first message, which must be a <see cref="Hello"/> or
    /// <see cref="Resume"/> within <see cref="WireConstants.HandshakeTimeout"/>. Anything else,
    /// silence or a closed link refuses (where it can) and closes; the result is then null.</summary>
    public static async Task<WireMessage?> FirstMessageAsync(Connection c, ChannelReader<WireMessage> inbox, TimeProvider time, CancellationToken ct)
    {
        WireMessage? first = null;
        try
        {
            first = await inbox.ReadAsync(ct).AsTask().WaitAsync(WireConstants.HandshakeTimeout, time, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is TimeoutException or ChannelClosedException or OperationCanceledException)
        {
        }
        if (first is Hello or Resume) return first;
        if (first != null) await RefuseAsync(c, new Refused(RefusalReason.ProtocolError, RefusalText(RefusalReason.ProtocolError))).ConfigureAwait(false);
        else await c.CloseAsync(CloseReason.ProtocolError, flush: false).ConfigureAwait(false);
        return null;
    }

    public static async Task RefuseAsync(Connection c, Refused refused)
    {
        c.TrySend(refused);
        await c.CloseAsync(CloseReason.LocalClose).ConfigureAwait(false);
    }

    /// <summary>Guest: sends <paramref name="opening"/> (a hello or a resume) and waits for the
    /// answer. A refusal is an <see cref="OnlineRefusedException"/>; silence or a closed link an
    /// <see cref="OnlineConnectException"/>.</summary>
    public static async Task<WireMessage> OpenAsync(Connection c, ChannelReader<WireMessage> inbox, WireMessage opening, TimeProvider time, CancellationToken ct)
    {
        c.TrySend(opening);
        WireMessage answer;
        try
        {
            answer = await inbox.ReadAsync(ct).AsTask().WaitAsync(WireConstants.HandshakeTimeout, time, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is TimeoutException or ChannelClosedException)
        {
            await c.CloseAsync(CloseReason.LocalClose, flush: false).ConfigureAwait(false);
            throw new OnlineConnectException("The host did not answer.", ex);
        }
        catch (OperationCanceledException)
        {
            // Never leave a live link behind: the host could attach it and wait forever.
            await c.CloseAsync(CloseReason.LocalClose, flush: false).ConfigureAwait(false);
            throw;
        }
        switch (answer)
        {
            case Refused r:
                await c.CloseAsync(CloseReason.LocalClose, flush: false).ConfigureAwait(false);
                throw new OnlineRefusedException(r.Reason, r.Text);
            case Welcome or Resumed:
                return answer;
            default:
                await c.CloseAsync(CloseReason.ProtocolError, flush: false).ConfigureAwait(false);
                throw new OnlineConnectException("The host sent something this version of Majik does not understand.");
        }
    }
}
