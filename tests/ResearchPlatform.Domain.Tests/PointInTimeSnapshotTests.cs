using ResearchPlatform.Domain.Common;
using ResearchPlatform.Domain.Entities;
using ResearchPlatform.Domain.Exceptions;

namespace ResearchPlatform.Domain.Tests;

public sealed class PointInTimeSnapshotTests
{
    private static readonly DateTimeOffset AsOfUtc = new(2026, 1, 6, 22, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Constructor_ThrowsWhenMarketBarIsOneTickAfterAsOf()
    {
        var futureBar = CreateBar("AAPL", new DateOnly(2026, 1, 6), AsOfUtc.AddTicks(1), "src");

        Assert.Throws<PointInTimeViolationException>(() =>
            new PointInTimeSnapshot(AsOfUtc, [futureBar], []));
    }

    [Fact]
    public void Constructor_ThrowsWhenNewsItemIsOneTickAfterAsOf()
    {
        var futureNews = CreateNews("n-1", AsOfUtc.AddMinutes(-5), AsOfUtc.AddTicks(1));

        Assert.Throws<PointInTimeViolationException>(() =>
            new PointInTimeSnapshot(AsOfUtc, [], [futureNews]));
    }

    [Fact]
    public void Constructor_AcceptsItemsWithAvailableAtExactlyEqualToAsOf()
    {
        var exactBar = CreateBar("AAPL", new DateOnly(2026, 1, 6), AsOfUtc, "src");
        var exactNews = CreateNews("n-1", AsOfUtc.AddMinutes(-1), AsOfUtc);

        var snapshot = new PointInTimeSnapshot(AsOfUtc, [exactBar], [exactNews]);

        Assert.Single(snapshot.MarketBars);
        Assert.Single(snapshot.NewsItems);
        Assert.True(ContentHash.IsValidSha256Hex(snapshot.SnapshotHash));
    }

    [Fact]
    public void Constructor_NormalizesNonUtcAsOfOffset()
    {
        var asOfMinus5 = new DateTimeOffset(2026, 1, 6, 17, 0, 0, TimeSpan.FromHours(-5));
        var validBar = CreateBar("AAPL", new DateOnly(2026, 1, 6), AsOfUtc, "src");
        var leakedBar = CreateBar("MSFT", new DateOnly(2026, 1, 6), AsOfUtc.AddTicks(1), "src");

        var snapshot = new PointInTimeSnapshot(asOfMinus5, [validBar], []);
        Assert.Equal(TimeSpan.Zero, snapshot.AsOfUtc.Offset);
        Assert.Equal(AsOfUtc.UtcTicks, snapshot.AsOfUtc.UtcTicks);

        Assert.Throws<PointInTimeViolationException>(() =>
            new PointInTimeSnapshot(asOfMinus5, [leakedBar], []));
    }

    [Fact]
    public void Constructor_SortsDeterministicallyAndSnapshotHashIsOrderInvariant()
    {
        var b1 = CreateBar("AAPL", new DateOnly(2026, 1, 5), AsOfUtc.AddDays(-1), "a");
        var b2 = CreateBar("AAPL", new DateOnly(2026, 1, 6), AsOfUtc.AddHours(-2), "a");
        var b3 = CreateBar("AAPL", new DateOnly(2026, 1, 6), AsOfUtc.AddHours(-1), "a");
        var b4 = CreateBar("AAPL", new DateOnly(2026, 1, 6), AsOfUtc.AddHours(-2), "b");
        var b5 = CreateBar("MSFT", new DateOnly(2026, 1, 5), AsOfUtc.AddDays(-1), "a");

        var n1 = CreateNews("n-1", AsOfUtc.AddHours(-3), AsOfUtc.AddHours(-2));
        var n2 = CreateNews("n-1", AsOfUtc.AddHours(-3), AsOfUtc.AddHours(-1));
        var n3 = CreateNews("n-2", AsOfUtc.AddHours(-2), AsOfUtc.AddHours(-1));

        var snapshot1 = new PointInTimeSnapshot(AsOfUtc, [b5, b3, b4, b1, b2], [n3, n2, n1]);
        var snapshot2 = new PointInTimeSnapshot(AsOfUtc, [b1, b2, b3, b4, b5], [n1, n2, n3]);

        Assert.Equal([b1, b2, b3, b4, b5], snapshot1.MarketBars);
        Assert.Equal([n1, n2, n3], snapshot1.NewsItems);
        Assert.Equal(snapshot1.SnapshotHash, snapshot2.SnapshotHash);
    }

    [Fact]
    public void SnapshotHash_ChangesWhenBarOrNewsItemOrAsOfDiffers()
    {
        var bar = CreateBar("AAPL", new DateOnly(2026, 1, 6), AsOfUtc.AddHours(-1), "src", close: 104m);
        var modifiedBar = CreateBar("AAPL", new DateOnly(2026, 1, 6), AsOfUtc.AddHours(-1), "src", close: 104.01m);
        var news = CreateNews("n-1", AsOfUtc.AddHours(-2), AsOfUtc.AddHours(-1), title: "Initial");
        var modifiedNews = CreateNews("n-1", AsOfUtc.AddHours(-2), AsOfUtc.AddHours(-1), title: "Updated");

        var baseline = new PointInTimeSnapshot(AsOfUtc, [bar], [news]);
        var diffAsOf = new PointInTimeSnapshot(AsOfUtc.AddSeconds(1), [bar], [news]);
        var diffBar = new PointInTimeSnapshot(AsOfUtc, [modifiedBar], [news]);
        var diffNews = new PointInTimeSnapshot(AsOfUtc, [bar], [modifiedNews]);
        var empty = new PointInTimeSnapshot(AsOfUtc, [], []);

        Assert.NotEqual(baseline.SnapshotHash, diffAsOf.SnapshotHash);
        Assert.NotEqual(baseline.SnapshotHash, diffBar.SnapshotHash);
        Assert.NotEqual(baseline.SnapshotHash, diffNews.SnapshotHash);
        Assert.NotEqual(baseline.SnapshotHash, empty.SnapshotHash);
        Assert.True(ContentHash.IsValidSha256Hex(empty.SnapshotHash));
    }

    [Fact]
    public void SnapshotManifest_RoundTripsCanonicalJsonDeterministically()
    {
        var b1 = CreateBar("MSFT", new DateOnly(2026, 1, 6), AsOfUtc.AddHours(-1), "src", close: 108m);
        var b2 = CreateBar("AAPL", new DateOnly(2026, 1, 5), AsOfUtc.AddDays(-1), "src", close: 102m);
        var n1 = CreateNews("n-2", AsOfUtc.AddHours(-2), AsOfUtc.AddHours(-1), "Second");
        var n2 = CreateNews("n-1", AsOfUtc.AddHours(-3), AsOfUtc.AddHours(-2), "First");

        var snapshot1 = new PointInTimeSnapshot(AsOfUtc, [b1, b2], [n1, n2]);
        var snapshot2 = new PointInTimeSnapshot(AsOfUtc, [b2, b1], [n2, n1]);

        var json1 = snapshot1.Manifest.ToCanonicalJson();
        var json2 = snapshot2.Manifest.ToCanonicalJson();
        Assert.Equal(json1, json2);

        var parsed = SnapshotManifest.FromJson(json1);
        Assert.Equal(2, parsed.MarketBars.Count);
        Assert.Equal("AAPL", parsed.MarketBars[0].Symbol);
        Assert.Equal(b2.ContentHash, parsed.MarketBars[0].ContentHash);
        Assert.Equal("MSFT", parsed.MarketBars[1].Symbol);
        Assert.Equal(b1.ContentHash, parsed.MarketBars[1].ContentHash);
        Assert.Equal(2, parsed.NewsItems.Count);
        Assert.Equal("n-1", parsed.NewsItems[0].Id);
        Assert.Equal(n2.ContentHash, parsed.NewsItems[0].ContentHash);
        Assert.Equal("n-2", parsed.NewsItems[1].Id);
        Assert.Equal(n1.ContentHash, parsed.NewsItems[1].ContentHash);
        Assert.Equal(json1, parsed.ToCanonicalJson());
    }

    [Fact]
    public void SnapshotManifest_RejectsDuplicateKeysAndMalformedJson()
    {
        var validHash = ContentHash.ComputeSha256Hex("ok");
        var barEntry = new MarketBarManifestEntry("SPY", new DateOnly(2026, 1, 6), "src", AsOfUtc, validHash);
        var newsEntry = new NewsItemManifestEntry("n-1", AsOfUtc, validHash);

        Assert.Throws<ArgumentException>(() => new SnapshotManifest([barEntry, barEntry], []));
        Assert.Throws<ArgumentException>(() => new SnapshotManifest([], [newsEntry, newsEntry]));

        Assert.Throws<FormatException>(() => SnapshotManifest.FromJson(""));
        Assert.Throws<FormatException>(() => SnapshotManifest.FromJson("not-json"));
        Assert.Throws<FormatException>(() => SnapshotManifest.FromJson("{}"));
        Assert.Throws<InvalidTimestampException>(() => SnapshotManifest.FromJson(
            $$"""{"market_bars":[{"symbol":"SPY","date":"2026-01-06","source":"src","available_at":"2026-01-06T22:00:00","content_hash":"{{validHash}}"}],"news_items":[]}"""));
        Assert.Throws<ArgumentException>(() => SnapshotManifest.FromJson(
            """{"market_bars":[],"news_items":[{"id":"n-1","available_at":"2026-01-06T22:00:00Z","content_hash":"bad"}]}"""));
    }

    private static MarketBar CreateBar(
        string symbol,
        DateOnly date,
        DateTimeOffset availableAtUtc,
        string source,
        decimal close = 104m) =>
        new(symbol, date, 100m, 110m, 95m, close, 1000, close, availableAtUtc, source);

    private static NewsItem CreateNews(
        string id,
        DateTimeOffset publishedAtUtc,
        DateTimeOffset availableAtUtc,
        string title = "Headline") =>
        new(id, publishedAtUtc, availableAtUtc, "wire", ["AAPL"], title, "Body text");
}
