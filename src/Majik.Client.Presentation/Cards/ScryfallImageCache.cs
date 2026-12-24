using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Majik.Client.Presentation.Cards;

/// <summary>Card images by card name, cached on disk forever. Every member is safe to call
/// from any thread; callers decide which thread turns a file into a texture.</summary>
public interface ICardImageCache
{
    /// <summary>The cached image file for <paramref name="cardName"/>, or null if not on disk yet.</summary>
    string? TryGetCached(string cardName);

    /// <summary>The image file for <paramref name="cardName"/>, downloading it once if needed.
    /// Null when there is none (unknown name, offline, network or server trouble). Never throws
    /// for network problems.</summary>
    Task<string?> GetAsync(string cardName, CancellationToken ct = default);

    /// <summary>Resolve image addresses for many names in as few requests as possible (a deck).</summary>
    Task PrefetchAsync(IEnumerable<string> cardNames, CancellationToken ct = default);

    /// <summary>No network at all: only cached files are returned.</summary>
    bool Offline { get; set; }
}

/// <summary>
/// <see cref="ICardImageCache"/> over the public Scryfall API. Names are resolved with
/// <c>POST https://api.scryfall.com/cards/collection</c> (up to 75 names a request): every
/// lookup goes through one batcher, so names asked for close together (a deck select screen,
/// a match's cards, <see cref="PrefetchAsync"/>) share a request instead of one each. A
/// multi-face card is asked for by its first face's name (see <c>LookupName</c>).
/// The "normal" image (of the named face of a double-faced card) is then fetched from the address
/// Scryfall returns (cards.scryfall.io) and written to <c>{dir}/{key}.jpg</c>.
/// Scryfall's rules: a descriptive User-Agent and an Accept header on every request, and no
/// more than 10 requests a second to api.scryfall.com (this class spaces those by at least
/// <see cref="MinInterval"/>, 100 ms by default). The image host has no rate limit, so images
/// download <see cref="ImageConcurrency"/> at a time without the spacing. A 429 is honoured
/// (Retry-After or doubling back-off) and nothing is ever downloaded twice. Only the card name
/// leaves the machine.
/// </summary>
public sealed class ScryfallImageCache : ICardImageCache, IDisposable
{
    public const string UserAgent = "MajikClient/0.1";
    public const string CollectionUrl = "https://api.scryfall.com/cards/collection";
    private const int BatchSize = 75;
    private const int MaxAttempts = 4;

    private readonly string _dir;
    private readonly HttpClient _http;
    private readonly Func<TimeSpan, CancellationToken, Task> _delay;
    private readonly TimeProvider _time;
    private readonly ICardInfoService _cards;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly Dictionary<string, string> _urls = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _missing = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Task<string?>> _inFlight = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _lock = new();
    private DateTime _lastRequest = DateTime.MinValue;
    private DateTime _downUntil = DateTime.MinValue;

    /// <param name="cacheDirectory">Where images live (created if missing).</param>
    /// <param name="handler">HTTP handler (tests pass a fake; the default is a real one).</param>
    /// <param name="delay">How to wait (tests pass a recorder).</param>
    /// <param name="cards">Which card a face name belongs to; the default is the engine's pool.</param>
    /// <param name="time">The clock for request spacing, the batch window and the cool-down
    /// (tests pass a fake one, so nothing depends on how fast the machine is).</param>
    public ScryfallImageCache(string cacheDirectory, HttpMessageHandler? handler = null,
        Func<TimeSpan, CancellationToken, Task>? delay = null, ICardInfoService? cards = null,
        TimeProvider? time = null)
    {
        _cards = cards ?? CardInfoService.Shared;
        _dir = cacheDirectory ?? throw new ArgumentNullException(nameof(cacheDirectory));
        Directory.CreateDirectory(_dir);
        _http = new HttpClient(handler ?? new HttpClientHandler(), disposeHandler: true) { Timeout = TimeSpan.FromSeconds(20) };
        _http.DefaultRequestHeaders.UserAgent.ParseAdd(UserAgent);
        _http.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        _http.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("image/*", 0.9));
        _time = time ?? TimeProvider.System;
        _delay = delay ?? ((wait, ct) => Task.Delay(wait, _time, ct));
    }

    /// <summary>Least time between two requests (Scryfall asks for 50-100 ms).</summary>
    public TimeSpan MinInterval { get; init; } = TimeSpan.FromMilliseconds(100);

    /// <summary>After a network failure, stop trying for this long.</summary>
    public TimeSpan NetworkCoolDown { get; init; } = TimeSpan.FromSeconds(60);

    /// <summary>How long the body of an answer may bring nothing (<see cref="HttpClient.Timeout"/>
    /// ends at the headers, since no answer is buffered). Not a limit on the whole body: a deck's
    /// images arrive side by side, so on a slow connection each may rightly take long.</summary>
    public static readonly TimeSpan BodyStallLimit = TimeSpan.FromSeconds(20);

    /// <summary>How long a lookup waits for other names to join its batch (zero: none).</summary>
    public TimeSpan BatchWindow { get; init; } = TimeSpan.FromMilliseconds(50);

    /// <summary>When set, awaited instead of <see cref="BatchWindow"/> before a lookup runs, so a
    /// test can hold the batch open until it has queued a known set of names (no timing).</summary>
    public Func<Task>? BatchGate { get; init; }

    /// <summary>How many names are waiting for the next collection lookup.</summary>
    public int QueuedCount
    {
        get { lock (_lock) return _queued.Count; }
    }

    /// <summary>Images downloading at once from the image host.</summary>
    public int ImageConcurrency { get; init; } = 4;

    private SemaphoreSlim? _imageGate;
    private SemaphoreSlim ImageGate => LazyInitializer.EnsureInitialized(ref _imageGate, () => new SemaphoreSlim(ImageConcurrency, ImageConcurrency));

    // Names waiting for a collection lookup, and the loop that sends them (both under _lock).
    private readonly List<string> _queued = new();
    private readonly HashSet<string> _queuedSet = new(StringComparer.OrdinalIgnoreCase);
    private Task? _lookups;

    /// <summary>Queue <paramref name="name"/> for the next collection lookup; completes once a
    /// lookup that included it has answered (or the network is unusable).</summary>
    private Task ResolveBatchedAsync(string name)
    {
        lock (_lock)
        {
            if (_queuedSet.Add(name)) _queued.Add(name);
            return _lookups ??= RunLookupsAsync();
        }
    }

    private async Task RunLookupsAsync()
    {
        await Task.Yield();
        if (BatchGate != null) await BatchGate().ConfigureAwait(false);
        else if (BatchWindow > TimeSpan.Zero) await Task.Delay(BatchWindow, _time).ConfigureAwait(false);
        while (true)
        {
            List<string> batch;
            lock (_lock)
            {
                if (_queued.Count == 0 || !CanUseNetwork)
                {
                    _queued.Clear();
                    _queuedSet.Clear();
                    _lookups = null;
                    return;
                }
                batch = _queued.Take(BatchSize).ToList();
                _queued.RemoveRange(0, batch.Count);
                foreach (var n in batch) _queuedSet.Remove(n);
            }
            await ResolveAsync(batch, CancellationToken.None).ConfigureAwait(false);
        }
    }

    public bool Offline { get; set; }

    /// <summary>The stable file name for a card: readable prefix plus a short hash of the name.</summary>
    public static string KeyFor(string cardName)
    {
        var name = cardName.Trim();
        var safe = new StringBuilder();
        foreach (var ch in name.ToLowerInvariant())
        {
            if (ch is >= 'a' and <= 'z' or >= '0' and <= '9') safe.Append(ch);
            else if (safe.Length > 0 && safe[^1] != '-') safe.Append('-');
            if (safe.Length >= 40) break;
        }
        var hash = Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(name.ToLowerInvariant())))[..10].ToLowerInvariant();
        return $"{safe.ToString().Trim('-')}-{hash}";
    }

    private string PathFor(string cardName) => Path.Combine(_dir, KeyFor(cardName) + ".jpg");

    public string? TryGetCached(string cardName)
    {
        if (string.IsNullOrWhiteSpace(cardName)) return null;
        var path = PathFor(cardName);
        return File.Exists(path) ? path : null;
    }

    public Task<string?> GetAsync(string cardName, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(cardName)) return Task.FromResult<string?>(null);
        if (TryGetCached(cardName) is { } hit) return Task.FromResult<string?>(hit);
        if (!CanUseNetwork) return Task.FromResult<string?>(null);
        lock (_lock)
        {
            if (_missing.Contains(cardName)) return Task.FromResult<string?>(null);
            // One download per name, however many callers ask at once.
            if (_inFlight.TryGetValue(cardName, out var running)) return running;
            var task = DownloadAsync(cardName, ct);
            _inFlight[cardName] = task;
            return task;
        }
    }

    private int _requests;

    /// <summary>HTTP requests this cache has sent (lookups, images and retries).</summary>
    public int RequestCount => Volatile.Read(ref _requests);

    /// <summary>How many of the distinct <paramref name="cardNames"/> have an image on disk.</summary>
    public (int Cached, int Total) Cached(IEnumerable<string> cardNames)
    {
        var names = cardNames.Where(n => !string.IsNullOrWhiteSpace(n)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        return (names.Count(n => TryGetCached(n) != null), names.Count);
    }

    public async Task PrefetchAsync(IEnumerable<string> cardNames, CancellationToken ct = default)
    {
        var names = cardNames.Where(n => !string.IsNullOrWhiteSpace(n)).Distinct(StringComparer.OrdinalIgnoreCase)
            .Where(n => TryGetCached(n) == null && !IsKnown(n)).ToList();
        for (var i = 0; i < names.Count && CanUseNetwork; i += BatchSize)
            await ResolveAsync(names.Skip(i).Take(BatchSize).ToList(), ct).ConfigureAwait(false);
    }

    private DateTime UtcNow => _time.GetUtcNow().UtcDateTime;

    private bool CanUseNetwork => !Offline && UtcNow >= _downUntil;

    private bool IsKnown(string name)
    {
        lock (_lock) return _urls.ContainsKey(name) || _missing.Contains(name);
    }

    private async Task<string?> DownloadAsync(string cardName, CancellationToken ct)
    {
        // The caller holds _lock until this task is in _inFlight, so it is there before the
        // finally below can run.
        await Task.Yield();
        try
        {
            string? url;
            lock (_lock) _urls.TryGetValue(cardName, out url);
            if (url == null)
            {
                await ResolveBatchedAsync(cardName).WaitAsync(ct).ConfigureAwait(false);
                lock (_lock) _urls.TryGetValue(cardName, out url);
            }
            if (url == null) return null;
            if (TryGetCached(cardName) is { } hit) return hit;

            using var response = await SendAsync(() => new HttpRequestMessage(HttpMethod.Get, url), ct, api: false).ConfigureAwait(false);
            if (response == null) return null;
            if (response.StatusCode == HttpStatusCode.NotFound)
            {
                lock (_lock) _missing.Add(cardName);
                return null;
            }
            if (!response.IsSuccessStatusCode) return null;
            var path = PathFor(cardName);
            var temp = path + "." + Guid.NewGuid().ToString("N")[..8] + ".part";
            try
            {
                await using (var file = File.Create(temp))
                    await CopyBodyAsync(response, file, ct).ConfigureAwait(false);
                File.Move(temp, path, overwrite: true);
            }
            finally
            {
                if (File.Exists(temp)) File.Delete(temp);
            }
            return path;
        }
        catch (Exception e) when (e is HttpRequestException or IOException or OperationCanceledException && !ct.IsCancellationRequested)
        {
            _downUntil = UtcNow + NetworkCoolDown;
            return null;
        }
        finally
        {
            // Before the task completes: whoever sees the result can ask again at once.
            lock (_lock) _inFlight.Remove(cardName);
        }
    }

    /// <summary>The body of <paramref name="response"/>, given up when nothing of it arrives for
    /// <see cref="BodyStallLimit"/>.</summary>
    private async Task CopyBodyAsync(HttpResponseMessage response, Stream to, CancellationToken ct)
    {
        using var stall = new CancellationTokenSource(BodyStallLimit, _time);
        using var reading = CancellationTokenSource.CreateLinkedTokenSource(ct, stall.Token);
        await using var body = await response.Content.ReadAsStreamAsync(reading.Token).ConfigureAwait(false);
        var buffer = new byte[16 * 1024];
        int count;
        while ((count = await body.ReadAsync(buffer, reading.Token).ConfigureAwait(false)) > 0)
        {
            await to.WriteAsync(buffer.AsMemory(0, count), ct).ConfigureAwait(false);
            stall.CancelAfter(BodyStallLimit);
        }
    }

    /// <summary>The name Scryfall is asked for. Its collection lookup does not know the joined
    /// "A // B" of any multi-face card (split, adventure, flip or double-faced), and a second
    /// face's name may also be another card's: so a multi-face card by its first face.</summary>
    private string LookupName(string name)
    {
        var whole = name.Contains(" // ", StringComparison.Ordinal) ? name
            : _cards.Get(name) == null ? _cards.GetFace(name)?.FaceOfCard
            : null;
        return whole?.Split(" // ")[0] ?? name;
    }

    /// <summary>One collection request: learn image addresses and which names do not exist.</summary>
    private async Task ResolveAsync(IReadOnlyList<string> names, CancellationToken ct)
    {
        try
        {
            var lookup = names.Distinct(StringComparer.OrdinalIgnoreCase)
                .ToDictionary(n => n, LookupName, StringComparer.OrdinalIgnoreCase);
            var body = JsonSerializer.Serialize(new { identifiers = lookup.Values.Distinct(StringComparer.OrdinalIgnoreCase).Select(n => new { name = n }) });
            using var response = await SendAsync(() => new HttpRequestMessage(HttpMethod.Post, CollectionUrl)
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json"),
            }, ct).ConfigureAwait(false);
            if (response is not { IsSuccessStatusCode: true }) return;
            using var answer = new MemoryStream();
            await CopyBodyAsync(response, answer, ct).ConfigureAwait(false);
            answer.Position = 0;
            using var doc = JsonDocument.Parse(answer);
            if (doc.RootElement.TryGetProperty("data", out var data))
            {
                var cards = data.EnumerateArray()
                    .Select(c => (Card: c, Full: c.TryGetProperty("name", out var n) ? n.GetString() ?? "" : ""))
                    .ToList();
                foreach (var asked in lookup.Keys)
                {
                    // A card of that name first; only then a card with a face of that name.
                    var face = 0;
                    var hit = cards.FindIndex(c => asked.Equals(c.Full, StringComparison.OrdinalIgnoreCase)
                        || asked.Equals(c.Full.Split(" // ")[0], StringComparison.OrdinalIgnoreCase));
                    if (hit < 0)
                        hit = cards.FindIndex(c => (face = Array.FindIndex(c.Full.Split(" // "), p => asked.Equals(p, StringComparison.OrdinalIgnoreCase))) > 0);
                    if (hit >= 0 && ImageOf(cards[hit].Card, face) is { } url)
                        lock (_lock) _urls[asked] = url;
                }
            }
            if (doc.RootElement.TryGetProperty("not_found", out var missing))
            {
                foreach (var m in missing.EnumerateArray())
                    if (m.TryGetProperty("name", out var n) && n.GetString() is { } name)
                        lock (_lock)
                            foreach (var asked in lookup.Where(l => l.Value.Equals(name, StringComparison.OrdinalIgnoreCase)))
                                _missing.Add(asked.Key);
            }
        }
        catch (JsonException)
        {
            // A malformed answer is treated like no answer; try again another session.
        }
        catch (Exception e) when (e is HttpRequestException or IOException or OperationCanceledException && !ct.IsCancellationRequested)
        {
            _downUntil = UtcNow + NetworkCoolDown;
        }
    }

    /// <summary>The picture of face <paramref name="face"/>: its own on a double-faced card, else
    /// the card's one picture. Never another face's.</summary>
    private static string? ImageOf(JsonElement card, int face)
    {
        if (card.TryGetProperty("card_faces", out var faces) && faces.GetArrayLength() > face
            && faces[face].TryGetProperty("image_uris", out var faceUris) && faceUris.TryGetProperty("normal", out var faceNormal))
            return faceNormal.GetString();
        if (card.TryGetProperty("image_uris", out var uris) && uris.TryGetProperty("normal", out var normal)) return normal.GetString();
        return null;
    }

    /// <summary>Send one request, retrying a 429 with back-off. API requests go one at a time,
    /// spaced by <see cref="MinInterval"/>; image requests (<paramref name="api"/> false) go up to
    /// <see cref="ImageConcurrency"/> at once. Null when Scryfall kept refusing.</summary>
    private async Task<HttpResponseMessage?> SendAsync(Func<HttpRequestMessage> make, CancellationToken ct, bool api = true)
    {
        var backoff = TimeSpan.FromSeconds(1);
        var gate = api ? _gate : ImageGate;
        for (var attempt = 1; attempt <= MaxAttempts; attempt++)
        {
            HttpResponseMessage response;
            await gate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                if (api)
                {
                    var since = UtcNow - _lastRequest;
                    if (since < MinInterval) await _delay(MinInterval - since, ct).ConfigureAwait(false);
                    _lastRequest = UtcNow;
                }
                using var request = make();
                Interlocked.Increment(ref _requests);
                response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
                if (api) _lastRequest = UtcNow;
            }
            finally
            {
                gate.Release();
            }
            if ((int)response.StatusCode != 429) return response;
            var wait = response.Headers.RetryAfter?.Delta ?? backoff;
            response.Dispose();
            if (attempt == MaxAttempts) break;
            await _delay(wait, ct).ConfigureAwait(false);
            backoff *= 2;
        }
        return null;
    }

    public void Dispose()
    {
        _http.Dispose();
        _gate.Dispose();
        _imageGate?.Dispose();
    }
}
