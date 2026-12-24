using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using Majik.Client.Presentation.Cards;
using Majik.Client.Session;
using Majik.Client.Session.Precons;

namespace Majik.Client.Presentation.Precons;

/// <summary>Why a precon list or deck could not be got.</summary>
public enum PreconFailure
{
    /// <summary>Offline is on, or the site could not be reached.</summary>
    Offline,

    /// <summary>The whole answer did not arrive within <see cref="PreconSource.TimeLimit"/>.</summary>
    TimedOut,

    /// <summary>The server's answer was not the file: see <see cref="PreconAnswer{T}.HttpStatus"/>.
    /// A redirect that is not followed is one of these.</summary>
    HttpError,

    /// <summary>The file does not match its published checksum, or the checksum is no checksum.</summary>
    WrongChecksum,

    /// <summary>The file is larger than any such file should be.</summary>
    TooLarge,

    /// <summary>The file, or the file name asked for, could not be read.</summary>
    Malformed,

    /// <summary>The file arrived but could not be saved on this PC.</summary>
    NotSaved,
}

/// <summary>What was got. <see cref="Value"/> with no <see cref="Failure"/>: a current copy.
/// Both: the site could not give a newer one, so this is the copy of <see cref="FetchedAt"/>.
/// No <see cref="Value"/>: nothing, for the reason given.</summary>
/// <param name="FetchedAt">When the copy in <paramref name="Value"/> was downloaded.</param>
/// <param name="HttpStatus">The server's status when the failure is <see cref="PreconFailure.HttpError"/>.</param>
public sealed record PreconAnswer<T>(T? Value, DateTimeOffset? FetchedAt, PreconFailure? Failure, int? HttpStatus = null)
    where T : class;

/// <summary>
/// The precon Commander decks of MTGJSON (mtgjson.com): the index and one deck file at a time,
/// downloaded only when asked for, checked against their published SHA-256 and kept on disk.
/// Nothing runs on the caller's thread, one request runs at a time, and only the file's address and
/// a generic User-Agent leave the machine. Every downloaded byte is untrusted: a time limit covers
/// the whole answer, its size is counted while it is read, redirects stay on the same https host,
/// and a file is parsed before it is saved and checked again when it is read back.
/// The checksum comes from the same site as the file: it shows a download that arrived whole and
/// undamaged, and says nothing about who made it. So a file that matches is no more trusted.
/// </summary>
public sealed class PreconSource : IDisposable
{
    public const string SiteHost = "mtgjson.com";
    public const string IndexUrl = "https://mtgjson.com/api/v5/DeckList.json";

    /// <summary>The time for one file and its checksum, body included, a second try and all.</summary>
    public static readonly TimeSpan TimeLimit = TimeSpan.FromSeconds(30);

    /// <summary>How long a saved index is used before a new one is asked for.</summary>
    public static readonly TimeSpan IndexAge = TimeSpan.FromHours(24);

    /// <summary>How long a saved deck is used before a new one is asked for.</summary>
    public static readonly TimeSpan DeckAge = TimeSpan.FromDays(30);

    internal const int MaxIndexBytes = 4 * 1024 * 1024;
    internal const int MaxDeckBytes = 8 * 1024 * 1024;
    internal const int MaxChecksumBytes = 256;
    private const int MaxRedirects = 2;
    private const int HashDigits = 64;

    private readonly string _dir;
    private readonly HttpClient _http;
    private readonly TimeProvider _time;
    private readonly SemaphoreSlim _gate = new(1, 1);

    /// <param name="cacheDirectory">Where the files are kept; made when something is saved.</param>
    /// <param name="handler">HTTP handler (tests pass a fake). It must not follow redirects.</param>
    /// <param name="time">The clock for the time limit and the age of a saved file.</param>
    public PreconSource(string cacheDirectory, HttpMessageHandler? handler = null, TimeProvider? time = null)
    {
        _dir = cacheDirectory ?? throw new ArgumentNullException(nameof(cacheDirectory));
        _http = new HttpClient(handler ?? DefaultHandler(), disposeHandler: true) { Timeout = Timeout.InfiniteTimeSpan };
        _http.DefaultRequestHeaders.UserAgent.ParseAdd(ScryfallImageCache.UserAgent);
        _http.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        _time = time ?? TimeProvider.System;
    }

    internal static HttpClientHandler DefaultHandler() => new()
    {
        AllowAutoRedirect = false,
        AutomaticDecompression = DecompressionMethods.None,
        UseCookies = false,
    };

    /// <summary>No network at all: only saved files are returned.</summary>
    public bool Offline { get; set; }

    /// <summary>The address of a deck file; <paramref name="fileName"/> must be a valid one.</summary>
    public static string DeckUrl(string fileName) =>
        MtgjsonJson.IsFileName(fileName)
            ? $"https://{SiteHost}/api/v5/decks/{fileName}.json"
            : throw new ArgumentException("Not a deck file name.", nameof(fileName));

    /// <summary>The Commander decks there are.</summary>
    /// <exception cref="OperationCanceledException"><paramref name="ct"/> was cancelled.</exception>
    public Task<PreconAnswer<PreconIndex>> GetIndexAsync(CancellationToken ct = default) =>
        Task.Run(() => GetAsync(IndexUrl, "DeckList.json", MaxIndexBytes, IndexAge, MtgjsonJson.ReadIndex, ct), ct);

    /// <summary>One deck, as a list to check (<c>DeckImport.Check</c>) and save.</summary>
    /// <exception cref="OperationCanceledException"><paramref name="ct"/> was cancelled.</exception>
    public Task<PreconAnswer<ParsedDeckList>> GetDeckAsync(string fileName, CancellationToken ct = default)
    {
        if (!MtgjsonJson.IsFileName(fileName))
            return Task.FromResult(new PreconAnswer<ParsedDeckList>(null, null, PreconFailure.Malformed));
        return Task.Run(() => GetAsync(DeckUrl(fileName), CacheName(fileName), MaxDeckBytes, DeckAge, MtgjsonJson.ReadDeck, ct), ct);
    }

    // A hash of the name as written, so that no downloaded text is in a path and two names that
    // differ only in case do not share a file.
    internal static string CacheName(string fileName) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(fileName)))[..32] + ".json";

    private async Task<PreconAnswer<T>> GetAsync<T>(string url, string file, int most, TimeSpan age,
        Func<ReadOnlyMemory<byte>, T> parse, CancellationToken ct) where T : class
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var path = Path.Combine(_dir, file);
            var (saved, savedAt) = ReadSaved(path, most, parse);
            if (saved != null)
            {
                var old = _time.GetUtcNow() - savedAt!.Value;
                // A time in the future says nothing about the file's age.
                if (old >= TimeSpan.Zero && old < age) return new(saved, savedAt, null);
            }
            ct.ThrowIfCancellationRequested();
            if (Offline) return new(saved, savedAt, PreconFailure.Offline);
            try
            {
                var (bytes, value) = await DownloadAsync(url, most, parse, ct).ConfigureAwait(false);
                ct.ThrowIfCancellationRequested();
                var now = _time.GetUtcNow();
                Save(path, bytes, now);
                return new(value, now, null);
            }
            catch (FetchFailed e)
            {
                return new(saved, savedAt, e.Failure, e.Status);
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    private sealed class FetchFailed(PreconFailure failure, int? status = null) : Exception
    {
        public PreconFailure Failure { get; } = failure;
        public int? Status { get; } = status;
    }

    private async Task<(byte[] Bytes, T Value)> DownloadAsync<T>(string url, int most,
        Func<ReadOnlyMemory<byte>, T> parse, CancellationToken ct) where T : class
    {
        using var limit = new CancellationTokenSource(TimeLimit, _time);
        using var both = CancellationTokenSource.CreateLinkedTokenSource(ct, limit.Token);
        try
        {
            // The files are rebuilt daily: one of the pair may be newer than the other, once.
            for (var attempt = 1; ; attempt++)
            {
                var bytes = await FetchAsync(url, most, both.Token).ConfigureAwait(false);
                var checksum = await FetchAsync(url + ".sha256", MaxChecksumBytes, both.Token).ConfigureAwait(false);
                var expected = HashIn(checksum) ?? throw new FetchFailed(PreconFailure.WrongChecksum);
                if (!SHA256.HashData(bytes).AsSpan().SequenceEqual(expected))
                {
                    if (attempt == 1) continue;
                    throw new FetchFailed(PreconFailure.WrongChecksum);
                }
                try
                {
                    return (bytes, parse(bytes));
                }
                catch (FormatException)
                {
                    throw new FetchFailed(PreconFailure.Malformed);
                }
            }
        }
        // A cancelled read may surface as an I/O error: the token says which it was.
        catch (Exception e) when (e is not FetchFailed)
        {
            ct.ThrowIfCancellationRequested();
            if (limit.IsCancellationRequested) throw new FetchFailed(PreconFailure.TimedOut);
            if (e is HttpRequestException or IOException or OperationCanceledException)
                throw new FetchFailed(PreconFailure.Offline);
            throw;
        }
    }

    private async Task<byte[]> FetchAsync(string url, int most, CancellationToken ct)
    {
        var address = new Uri(url);
        for (var redirects = 0; ; redirects++)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, address);
            using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct)
                .ConfigureAwait(false);
            var status = (int)response.StatusCode;
            if (status is 301 or 302 or 303 or 307 or 308)
            {
                if (redirects == MaxRedirects || response.Headers.Location is not { } to
                    || !Uri.TryCreate(address, to, out var next) || !MayFollow(next))
                    throw new FetchFailed(PreconFailure.HttpError, status);
                address = next;
                continue;
            }
            if (response.StatusCode != HttpStatusCode.OK) throw new FetchFailed(PreconFailure.HttpError, status);

            // Counted as it is read: what Content-Length says is not a limit.
            var body = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            using var read = new MemoryStream();
            var buffer = new byte[64 * 1024];
            int count;
            while ((count = await body.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
            {
                if (read.Length + count > most) throw new FetchFailed(PreconFailure.TooLarge);
                read.Write(buffer, 0, count);
            }
            return read.ToArray();
        }
    }

    private static bool MayFollow(Uri to) =>
        to.Scheme == Uri.UriSchemeHttps && to.IsDefaultPort && to.UserInfo.Length == 0
        && string.Equals(to.Host, SiteHost, StringComparison.OrdinalIgnoreCase);

    // The first word of a .sha256 file, when it is 64 hex digits.
    private static byte[]? HashIn(byte[] checksum)
    {
        var words = Encoding.ASCII.GetString(checksum).Split((char[]?)null, 2, StringSplitOptions.RemoveEmptyEntries);
        return words.Length > 0 && words[0].Length == HashDigits && words[0].All(char.IsAsciiHexDigit)
            ? Convert.FromHexString(words[0])
            : null;
    }

    // One file, the checksum's digits and then the bytes, written aside and moved: a failure or a
    // second client at any moment leaves the old copy or the new one, never a mix.
    private static void Save(string path, byte[] bytes, DateTimeOffset now)
    {
        var temp = path + "." + Guid.NewGuid().ToString("N")[..8] + ".part";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
            using (var file = File.Create(temp))
            {
                file.Write(Encoding.ASCII.GetBytes(Convert.ToHexStringLower(SHA256.HashData(bytes))));
                file.Write(bytes);
            }
            File.SetLastWriteTimeUtc(temp, now.UtcDateTime);
            File.Move(temp, path, overwrite: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw new FetchFailed(PreconFailure.NotSaved);
        }
        finally
        {
            TryDelete(temp);
        }
    }

    // A saved file that no longer matches its checksum, or cannot be read, is deleted.
    private static (T? Value, DateTimeOffset? At) ReadSaved<T>(string path, int most, Func<ReadOnlyMemory<byte>, T> parse)
        where T : class
    {
        try
        {
            var file = new FileInfo(path);
            if (!file.Exists) return default;
            if (file.Length <= HashDigits + most)
            {
                var saved = File.ReadAllBytes(path);
                if (saved.Length > HashDigits && HashIn(saved[..HashDigits]) is { } expected
                    && SHA256.HashData(saved.AsSpan(HashDigits)).AsSpan().SequenceEqual(expected))
                    return (parse(saved.AsMemory(HashDigits)), new DateTimeOffset(file.LastWriteTimeUtc, TimeSpan.Zero));
            }
        }
        catch (FormatException)
        {
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return default; // In use or not ours to read: not proof that it is bad.
        }
        TryDelete(path);
        return default;
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }
    }

    public void Dispose() => _http.Dispose();
}
