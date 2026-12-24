using System.Net;
using System.Text;
using Majik.Client.Presentation.Cards;
using Microsoft.Extensions.Time.Testing;

namespace Majik.Client.Presentation.Tests;

/// <summary>The image cache against a fake Scryfall and a fake clock: never touches the network,
/// and no result depends on how fast the machine is (#119).</summary>
public sealed class ScryfallImageCacheTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "majik-img-tests-" + Guid.NewGuid().ToString("N"));
    private readonly FakeScryfall _fake = new();
    private readonly List<TimeSpan> _waits = new();
    private readonly FakeTimeProvider _time = new();

    /// <summary>Records the wait and lets that much time pass on the fake clock.</summary>
    private Task Wait(TimeSpan wait, CancellationToken ct)
    {
        lock (_waits) _waits.Add(wait);
        _time.Advance(wait);
        return Task.CompletedTask;
    }

    private ScryfallImageCache Cache() => new(_dir, _fake, Wait, time: _time) { BatchWindow = TimeSpan.Zero };

    /// <summary>A cache whose first lookup waits until <paramref name="names"/> names are queued,
    /// so batching is tested without depending on how fast the machine queues them.</summary>
    private ScryfallImageCache GatedCache(int names)
    {
        ScryfallImageCache cache = null!;
        cache = new(_dir, _fake, Wait, time: _time)
        {
            BatchGate = async () => { while (cache.QueuedCount < names) await Task.Delay(1); },
        };
        return cache;
    }

    public void Dispose()
    {
        if (Directory.Exists(_dir)) Directory.Delete(_dir, true);
    }

    [Fact]
    public async Task Miss_DownloadsOnce_ThenServesFromDisk()
    {
        _fake.Card("Lightning Bolt");
        using var cache = Cache();

        var path = await cache.GetAsync("Lightning Bolt");
        var again = await cache.GetAsync("Lightning Bolt");

        path.Should().NotBeNull();
        File.ReadAllBytes(path!).Should().Equal(FakeScryfall.Jpeg);
        again.Should().Be(path);
        _fake.Requests.Should().HaveCount(2); // one collection lookup, one image
        using var fresh = Cache();
        fresh.TryGetCached("Lightning Bolt").Should().Be(path);
        (await fresh.GetAsync("Lightning Bolt")).Should().Be(path);
        _fake.Requests.Should().HaveCount(2, "a cached image is never downloaded again");
    }

    /// <summary>#355566487: HttpClient.Timeout ends at the headers, so a body that stops coming
    /// was waited for without end.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ABodyThatNeverEnds_IsGivenUp(bool image)
    {
        _fake.Card("Lightning Bolt");
        var body = new Stalled();
        using var cache = new ScryfallImageCache(_dir, new StallingBody(_fake, image, body), Wait, time: _time)
        {
            BatchWindow = TimeSpan.Zero,
        };

        var asked = cache.GetAsync("Lightning Bolt");
        await body.Reading.Task;
        _time.Advance(ScryfallImageCache.BodyStallLimit);

        (await asked).Should().BeNull();
        Directory.GetFiles(_dir).Should().BeEmpty();

        // It can be asked for again once the pause after a network failure is over.
        _time.Advance(cache.NetworkCoolDown);
        using var second = new CancellationTokenSource();
        var again = cache.GetAsync("Lightning Bolt", second.Token);
        again.Should().NotBeSameAs(asked);
        second.Cancel();
        await FluentActions.Awaiting(() => again).Should().ThrowAsync<OperationCanceledException>();
    }

    /// <summary>A deck's images arrive side by side, so on a slow connection one may take minutes.
    /// As long as something arrives it is waited for.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ASlowBodyThatKeepsComing_IsWaitedFor(bool image)
    {
        _fake.Card("Lightning Bolt");
        using var cache = new ScryfallImageCache(_dir, new SlowBody(_fake, image, _time), Wait, time: _time)
        {
            BatchWindow = TimeSpan.Zero,
        };

        (await cache.GetAsync("Lightning Bolt")).Should().NotBeNull();
        _time.GetUtcNow().Should().BeAfter(_time.Start + 2 * ScryfallImageCache.BodyStallLimit);
    }

    private sealed class SlowBody(HttpMessageHandler inner, bool image, FakeTimeProvider time) : DelegatingHandler(inner)
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var response = await base.SendAsync(request, ct);
            if (image == (request.Method == HttpMethod.Get))
                response.Content = new StreamContent(new Trickle(await response.Content.ReadAsByteArrayAsync(ct), time));
            return response;
        }
    }

    /// <summary>A body in five parts, each just inside the stall limit.</summary>
    private sealed class Trickle(byte[] body, FakeTimeProvider time) : MemoryStream(body)
    {
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default)
        {
            if (Position < Length) time.Advance(ScryfallImageCache.BodyStallLimit - TimeSpan.FromSeconds(1));
            ct.ThrowIfCancellationRequested();
            return ValueTask.FromResult(Read(buffer.Span[..Math.Min(buffer.Length, (int)Length / 5 + 1)]));
        }
    }

    private sealed class StallingBody(HttpMessageHandler inner, bool image, Stream body) : DelegatingHandler(inner)
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var response = await base.SendAsync(request, ct);
            if (image == (request.Method == HttpMethod.Get)) response.Content = new StreamContent(body);
            return response;
        }
    }

    [Fact]
    public async Task SplitCard_IsAskedByItsFirstHalf_AndKeyedByItsCombinedName()
    {
        _fake.Card("Wear // Tear");
        using var cache = Cache();

        var path = await cache.GetAsync("Wear // Tear");

        path.Should().NotBeNull();
        _fake.Requests[0].Body.Should().Be("{\"identifiers\":[{\"name\":\"Wear\"}]}");
        cache.TryGetCached("Wear // Tear").Should().Be(path);
        ScryfallImageCache.KeyFor("Wear // Tear").Should().StartWith("wear-tear-").And.NotBe(ScryfallImageCache.KeyFor("Wear"));
    }

    [Fact]
    public async Task EveryRequest_SendsAGenericUserAgentAndAccept_AndOnlyTheCardName()
    {
        _fake.Card("Lightning Bolt");
        using var cache = Cache();

        await cache.GetAsync("Lightning Bolt");

        foreach (var r in _fake.Requests)
        {
            r.UserAgent.Should().Be("MajikClient/0.1");
            r.Accept.Should().Contain("application/json");
            r.Uri.Host.Should().BeOneOf("api.scryfall.com", "cards.scryfall.io");
        }
        _fake.Requests[0].Body.Should().Be("{\"identifiers\":[{\"name\":\"Lightning Bolt\"}]}");
        var machine = Environment.MachineName;
        var user = Environment.UserName;
        _fake.Requests.Should().NotContain(r => r.Body.Contains(machine) || r.Body.Contains(user) || r.UserAgent.Contains(user));
    }

    [Fact]
    public async Task ApiRequests_AreSpacedAtLeastTheMinimumInterval_ImagesAreNot()
    {
        foreach (var n in new[] { "A", "B", "C" }) _fake.Card(n);
        using var cache = Cache();

        foreach (var n in new[] { "A", "B", "C" }) await cache.GetAsync(n);

        _fake.Requests.Should().HaveCount(6);
        _waits.Should().Equal([TimeSpan.FromMilliseconds(100), TimeSpan.FromMilliseconds(100)],
            "every lookup after the first waits for the gap; the image host has no rate limit");
    }

    [Theory]
    [InlineData(30, 70)]
    [InlineData(100, 0)]
    [InlineData(150, 0)]
    public async Task TimeSpentSinceTheLastLookup_CountsTowardTheGap(int imageMs, int waitMs)
    {
        foreach (var n in new[] { "A", "B" }) _fake.Card(n);
        _fake.OnImage = () => _time.Advance(TimeSpan.FromMilliseconds(imageMs));
        using var cache = Cache();

        foreach (var n in new[] { "A", "B" }) await cache.GetAsync(n);

        _waits.Should().Equal(waitMs == 0 ? [] : [TimeSpan.FromMilliseconds(waitMs)]);
    }

    [Fact]
    public async Task NamesAskedTogether_ShareOneLookup()
    {
        var names = Enumerable.Range(1, 30).Select(i => $"Card {i}").ToList();
        foreach (var n in names) _fake.Card(n);
        using var cache = GatedCache(30);

        var paths = await Task.WhenAll(names.Select(n => cache.GetAsync(n)));

        paths.Should().OnlyContain(p => p != null);
        _fake.Requests.Count(r => r.Uri.Host == "api.scryfall.com").Should().Be(1, "the 30 names went in one collection request");
        _fake.Requests.Count(r => r.Uri.Host == "cards.scryfall.io").Should().Be(30);
    }

    [Fact]
    public async Task MoreThan75NamesAskedTogether_AreSplitIntoBatchesOf75()
    {
        var names = Enumerable.Range(1, 80).Select(i => $"Card {i}").ToList();
        foreach (var n in names) _fake.Card(n);
        using var cache = GatedCache(80);

        await Task.WhenAll(names.Select(n => cache.GetAsync(n)));

        _fake.Requests.Count(r => r.Uri.Host == "api.scryfall.com").Should().Be(2);
    }

    [Fact]
    public async Task UnknownName_IsRememberedAndNotAskedAgain()
    {
        using var cache = Cache();

        (await cache.GetAsync("Not A Card")).Should().BeNull();
        (await cache.GetAsync("Not A Card")).Should().BeNull();

        _fake.Requests.Should().HaveCount(1);
    }

    [Fact]
    public async Task ImageNotFound_ReturnsNull_WithoutAPartialFile()
    {
        _fake.Card("Lightning Bolt");
        _fake.ImageStatus = HttpStatusCode.NotFound;
        using var cache = Cache();

        (await cache.GetAsync("Lightning Bolt")).Should().BeNull();

        Directory.GetFiles(_dir).Should().BeEmpty();
    }

    [Fact]
    public async Task FailedDownload_LeavesNoFile_AndGoesQuietForAWhile()
    {
        _fake.Card("Lightning Bolt");
        _fake.FailImages = true;
        using var cache = Cache();

        (await cache.GetAsync("Lightning Bolt")).Should().BeNull();
        var count = _fake.Requests.Count;
        _time.Advance(cache.NetworkCoolDown - TimeSpan.FromTicks(1));
        (await cache.GetAsync("Lightning Bolt")).Should().BeNull();

        Directory.GetFiles(_dir).Should().BeEmpty();
        _fake.Requests.Should().HaveCount(count, "after a network failure the cache stops asking for a while");

        _fake.FailImages = false;
        _time.Advance(TimeSpan.FromTicks(1));
        (await cache.GetAsync("Lightning Bolt")).Should().NotBeNull("the cool-down is over");
    }

    [Fact]
    public async Task AFinishedDownload_IsNotHandedToTheNextCaller()
    {
        _fake.Card("Lightning Bolt");
        _fake.FailImages = true;
        using var attached = new ManualResetEventSlim();
        _fake.OnImage = attached.Wait;
        using var cache = Cache();

        // Asks again the moment the failed download completes, before anything else queued then.
        var next = cache.GetAsync("Lightning Bolt").ContinueWith(_ =>
        {
            _fake.FailImages = false;
            _time.Advance(cache.NetworkCoolDown);
            return cache.GetAsync("Lightning Bolt");
        }, TaskContinuationOptions.ExecuteSynchronously);
        attached.Set();

        (await await next).Should().NotBeNull("a download that has ended is not in flight any more");
    }

    [Fact]
    public async Task DoubleFacedCard_ResolvesByItsFrontFaceName()
    {
        _fake.DoubleFaced("Delver of Secrets // Insectile Aberration");
        using var cache = Cache();

        var path = await cache.GetAsync("Delver of Secrets");

        path.Should().NotBeNull();
        _fake.Requests[1].Uri.AbsolutePath.Should().EndWith("front.jpg");
    }

    [Fact]
    public async Task BackFace_GetsTheSecondFacesImage_CachedUnderItsOwnName()
    {
        // #176: Scryfall is asked for the card by its front name; the back face's picture is card_faces[1].
        _fake.DoubleFaced("Delver of Secrets // Insectile Aberration");
        using var cache = Cache();

        var path = await cache.GetAsync("Insectile Aberration");

        path.Should().NotBeNull();
        _fake.Requests[0].Body.Should().Be("{\"identifiers\":[{\"name\":\"Delver of Secrets\"}]}");
        _fake.Requests[1].Uri.AbsolutePath.Should().EndWith("back.jpg");
        cache.TryGetCached("Insectile Aberration").Should().Be(path);
        cache.TryGetCached("Delver of Secrets").Should().BeNull("the front is a picture of its own");
    }

    [Fact]
    public async Task Prefetch_OfBothFaces_AsksOnce_AndDownloadsEachPicture()
    {
        _fake.DoubleFaced("Delver of Secrets // Insectile Aberration");
        using var cache = Cache();
        string[] names = ["Delver of Secrets", "Insectile Aberration"];

        await cache.PrefetchAsync(names);
        foreach (var n in names) await cache.GetAsync(n);

        _fake.Requests[0].Body.Should().Be("{\"identifiers\":[{\"name\":\"Delver of Secrets\"}]}");
        _fake.Requests.Select(r => r.Uri.AbsolutePath).Skip(1).Should().Equal("/normal/front.jpg", "/normal/back.jpg");
        cache.Cached(names).Should().Be((2, 2));
    }

    [Theory]
    [InlineData("Wear // Tear", "Wear", "Tear")]
    [InlineData("Brazen Borrower // Petty Theft", "Brazen Borrower", "Petty Theft")]
    [InlineData("Akki Lavarunner // Tok-Tok, Volcano Born", "Akki Lavarunner", "Tok-Tok, Volcano Born")]
    public async Task OneSidedCard_ByEitherFaceOrBothNames_GetsItsOnePicture(string card, string first, string second)
    {
        // Split, adventure and flip: Scryfall answers a face name and never the joined one.
        _fake.Card(card);
        using var cache = Cache();

        (await cache.GetAsync(second)).Should().NotBeNull();
        (await cache.GetAsync(card)).Should().NotBeNull("CardFace.ImageName asks by the whole name");

        var asked = $"{{\"identifiers\":[{{\"name\":\"{first}\"}}]}}";
        _fake.Requests.Where(r => r.Uri.Host == "api.scryfall.com").Select(r => r.Body).Should().Equal(asked, asked);
        _fake.Requests.Where(r => r.Uri.Host == "cards.scryfall.io").Select(r => Uri.UnescapeDataString(r.Uri.AbsolutePath))
            .Should().Equal($"/normal/{card}.jpg", $"/normal/{card}.jpg");
    }

    [Fact]
    public async Task BackFaceOfACardScryfallDoesNotHave_IsRememberedAndNotAskedAgain()
    {
        using var cache = Cache();

        (await cache.GetAsync("Insectile Aberration")).Should().BeNull();
        (await cache.GetAsync("Insectile Aberration")).Should().BeNull();

        _fake.Requests.Should().HaveCount(1);
    }

    [Fact]
    public async Task TooManyRequests_BacksOff_AndRetries()
    {
        _fake.Card("Lightning Bolt");
        _fake.TooManyFirst = 2;
        using var cache = Cache();

        var path = await cache.GetAsync("Lightning Bolt");

        path.Should().NotBeNull();
        _waits.Should().Contain(TimeSpan.FromSeconds(3), "Retry-After is honoured");
        _fake.Requests.Should().HaveCount(4);
    }

    [Fact]
    public async Task Offline_ServesOnlyCachedImages_AndSendsNothing()
    {
        using var cache = Cache();
        cache.Offline = true;

        (await cache.GetAsync("Lightning Bolt")).Should().BeNull();
        await cache.PrefetchAsync(["Lightning Bolt", "Mountain"]);

        _fake.Requests.Should().BeEmpty();
    }

    [Fact]
    public async Task Prefetch_ResolvesADeckInBatchesOf75_ThenImagesNeedNoLookup()
    {
        var names = Enumerable.Range(0, 80).Select(i => $"Card {i}").ToList();
        foreach (var n in names) _fake.Card(n);
        using var cache = Cache();

        await cache.PrefetchAsync(names);
        await cache.GetAsync("Card 3");

        _fake.Requests.Count(r => r.Uri.Host == "api.scryfall.com").Should().Be(2);
        _fake.Requests.Count(r => r.Uri.Host == "cards.scryfall.io").Should().Be(1);
    }

    [Fact]
    public async Task RequestCount_CountsEveryRequest_AndAWarmCacheMakesNone()
    {
        var deck = new[] { "Goblin Guide", "Lightning Bolt", "Goblin Guide" };
        foreach (var n in deck) _fake.Card(n);
        using (var cold = Cache())
        {
            cold.Cached(deck).Should().Be((0, 2));
            await cold.PrefetchAsync(deck);
            foreach (var n in deck) await cold.GetAsync(n);
            cold.RequestCount.Should().Be(_fake.Requests.Count).And.Be(3, "one lookup for both names, one image each");
            cold.Cached(deck).Should().Be((2, 2));
        }

        using var warm = Cache();
        await warm.PrefetchAsync(deck);
        foreach (var n in deck) await warm.GetAsync(n);
        warm.RequestCount.Should().Be(0);
    }

    [Fact]
    public void Key_IsStableAndFileSafe()
    {
        var key = ScryfallImageCache.KeyFor("Ragavan, Nimble Pilferer");

        key.Should().Be(ScryfallImageCache.KeyFor("Ragavan, Nimble Pilferer"));
        key.Should().MatchRegex("^[a-z0-9-]+$").And.StartWith("ragavan-nimble-pilferer-");
        ScryfallImageCache.KeyFor("Fire // Ice").Should().NotBe(ScryfallImageCache.KeyFor("Fire"));
    }

    private sealed record Seen(Uri Uri, string UserAgent, string Accept, string Body);

    /// <summary>Answers like Scryfall's collection endpoint and image host: a card is found by
    /// one face's name, never by the joined "A // B" of a multi-face card.</summary>
    private sealed class FakeScryfall : HttpMessageHandler
    {
        public static readonly byte[] Jpeg = [0xFF, 0xD8, 0xFF, 0xE0, 1, 2, 3, 0xFF, 0xD9];
        private readonly Dictionary<string, string> _cards = new(StringComparer.OrdinalIgnoreCase);

        public List<Seen> Requests { get; } = new();
        public HttpStatusCode ImageStatus { get; set; } = HttpStatusCode.OK;
        public bool FailImages { get; set; }
        public int TooManyFirst { get; set; }
        public Action? OnImage { get; set; }

        public void Card(string name) =>
            _cards[name] = $"{{\"name\":\"{name}\",\"image_uris\":{{\"normal\":\"https://cards.scryfall.io/normal/{Uri.EscapeDataString(name)}.jpg\"}}}}";

        public void DoubleFaced(string name) =>
            _cards[name] = $"{{\"name\":\"{name}\",\"card_faces\":[{{\"image_uris\":{{\"normal\":\"https://cards.scryfall.io/normal/front.jpg\"}}}},{{\"image_uris\":{{\"normal\":\"https://cards.scryfall.io/normal/back.jpg\"}}}}]}}";

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var body = request.Content == null ? "" : await request.Content.ReadAsStringAsync(ct);
            lock (Requests) Requests.Add(new Seen(request.RequestUri!, request.Headers.UserAgent.ToString(), request.Headers.Accept.ToString(), body));
            if (TooManyFirst > 0)
            {
                TooManyFirst--;
                var busy = new HttpResponseMessage((HttpStatusCode)429);
                busy.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.FromSeconds(3));
                return busy;
            }
            if (request.RequestUri!.Host == "api.scryfall.com")
            {
                using var doc = System.Text.Json.JsonDocument.Parse(body);
                var asked = doc.RootElement.GetProperty("identifiers").EnumerateArray().Select(i => i.GetProperty("name").GetString()!).ToList();
                var data = new List<string>();
                var missing = new List<string>();
                foreach (var a in asked)
                {
                    var hit = _cards.FirstOrDefault(c => c.Key.Split(" // ").Contains(a, StringComparer.OrdinalIgnoreCase));
                    if (hit.Value != null) data.Add(hit.Value);
                    else missing.Add($"{{\"name\":\"{a}\"}}");
                }
                var json = $"{{\"object\":\"list\",\"not_found\":[{string.Join(",", missing)}],\"data\":[{string.Join(",", data)}]}}";
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
            }
            OnImage?.Invoke();
            if (FailImages) throw new HttpRequestException("connection reset");
            return ImageStatus == HttpStatusCode.OK
                ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(Jpeg) }
                : new HttpResponseMessage(ImageStatus);
        }
    }
}
