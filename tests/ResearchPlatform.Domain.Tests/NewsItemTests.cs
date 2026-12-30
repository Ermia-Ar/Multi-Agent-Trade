using ResearchPlatform.Domain.Common;
using ResearchPlatform.Domain.Entities;
using ResearchPlatform.Domain.Exceptions;

namespace ResearchPlatform.Domain.Tests;

public sealed class NewsItemTests
{
    private static readonly DateTimeOffset PublishedUtc =
        new(2026, 1, 6, 14, 0, 0, TimeSpan.Zero);

    private static readonly DateTimeOffset AvailableUtc =
        new(2026, 1, 6, 14, 5, 0, TimeSpan.Zero);

    [Fact]
    public void ContentHash_IsLowercase64CharSha256Hex()
    {
        var item = CreateDefault();

        Assert.Equal(64, item.ContentHash.Length);
        Assert.True(ContentHash.IsValidSha256Hex(item.ContentHash));
    }

    [Fact]
    public void ContentHash_IsDeterministicAcrossSymbolOrderCasingAndEquivalentOffsets()
    {
        var itemA = new NewsItem(
            id: "news-001",
            publishedAtUtc: PublishedUtc,
            availableAtUtc: AvailableUtc,
            source: "reuters",
            symbols: ["msft", " aapl ", "AAPL", " "],
            title: "Earnings beat",
            content: "Quarterly results beat expectations.",
            url: "https://example.com/news-001");

        var itemB = new NewsItem(
            id: " news-001 ",
            publishedAtUtc: new DateTimeOffset(2026, 1, 6, 9, 0, 0, TimeSpan.FromHours(-5)),
            availableAtUtc: new DateTimeOffset(2026, 1, 6, 9, 5, 0, TimeSpan.FromHours(-5)),
            source: " reuters ",
            symbols: ["AAPL", "MSFT"],
            title: " Earnings beat ",
            content: " Quarterly results beat expectations. ",
            url: " https://example.com/news-001 ");

        Assert.Equal(["AAPL", "MSFT"], itemA.Symbols);
        Assert.Equal(["AAPL", "MSFT"], itemB.Symbols);
        Assert.Equal(TimeSpan.Zero, itemB.PublishedAtUtc.Offset);
        Assert.Equal(TimeSpan.Zero, itemB.AvailableAtUtc.Offset);
        Assert.Equal(itemA.ContentHash, itemB.ContentHash);
        Assert.True(itemA.HasSameContentAs(itemB));
    }

    [Theory]
    [InlineData("id")]
    [InlineData("published_at")]
    [InlineData("available_at")]
    [InlineData("source")]
    [InlineData("symbols")]
    [InlineData("title")]
    [InlineData("content")]
    [InlineData("url")]
    [InlineData("url_null")]
    public void ContentHash_ChangesWhenAnySemanticFieldChanges(string field)
    {
        var baseline = CreateDefault();

        var modified = field switch
        {
            "id" => new NewsItem("news-002", PublishedUtc, AvailableUtc, "reuters", ["AAPL", "MSFT"], "Earnings beat", "Quarterly results beat expectations.", "https://example.com/news-001"),
            "published_at" => new NewsItem("news-001", PublishedUtc.AddSeconds(1), AvailableUtc, "reuters", ["AAPL", "MSFT"], "Earnings beat", "Quarterly results beat expectations.", "https://example.com/news-001"),
            "available_at" => new NewsItem("news-001", PublishedUtc, AvailableUtc.AddSeconds(1), "reuters", ["AAPL", "MSFT"], "Earnings beat", "Quarterly results beat expectations.", "https://example.com/news-001"),
            "source" => new NewsItem("news-001", PublishedUtc, AvailableUtc, "bloomberg", ["AAPL", "MSFT"], "Earnings beat", "Quarterly results beat expectations.", "https://example.com/news-001"),
            "symbols" => new NewsItem("news-001", PublishedUtc, AvailableUtc, "reuters", ["AAPL", "NVDA"], "Earnings beat", "Quarterly results beat expectations.", "https://example.com/news-001"),
            "title" => new NewsItem("news-001", PublishedUtc, AvailableUtc, "reuters", ["AAPL", "MSFT"], "Earnings miss", "Quarterly results beat expectations.", "https://example.com/news-001"),
            "content" => new NewsItem("news-001", PublishedUtc, AvailableUtc, "reuters", ["AAPL", "MSFT"], "Earnings beat", "Revised quarterly results.", "https://example.com/news-001"),
            "url" => new NewsItem("news-001", PublishedUtc, AvailableUtc, "reuters", ["AAPL", "MSFT"], "Earnings beat", "Quarterly results beat expectations.", "https://example.com/news-002"),
            "url_null" => new NewsItem("news-001", PublishedUtc, AvailableUtc, "reuters", ["AAPL", "MSFT"], "Earnings beat", "Quarterly results beat expectations.", null),
            _ => throw new ArgumentOutOfRangeException(nameof(field))
        };

        Assert.NotEqual(baseline.ContentHash, modified.ContentHash);
        Assert.False(baseline.HasSameContentAs(modified));
    }

    [Fact]
    public void Constructor_RejectsPublishedAtAfterAvailableAt()
    {
        var publishedAfterAvailable = AvailableUtc.AddTicks(1);

        Assert.Throws<InvalidTimestampException>(() => new NewsItem(
            "news-001",
            publishedAfterAvailable,
            AvailableUtc,
            "reuters",
            ["AAPL"],
            "Title",
            "Content"));
    }

    [Fact]
    public void Constructor_AcceptsPublishedAtEqualToAvailableAt()
    {
        var item = new NewsItem(
            "news-001",
            AvailableUtc,
            AvailableUtc,
            "reuters",
            ["AAPL"],
            "Title",
            "Content");

        Assert.Equal(item.PublishedAtUtc, item.AvailableAtUtc);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Constructor_NormalizesBlankUrlToNull(string? url)
    {
        var item = new NewsItem(
            "news-001",
            PublishedUtc,
            AvailableUtc,
            "reuters",
            ["AAPL"],
            "Title",
            "Content",
            url);

        Assert.Null(item.Url);
    }

    [Fact]
    public void Constructor_AllowsNullOrEmptySymbols()
    {
        var withNull = new NewsItem("news-001", PublishedUtc, AvailableUtc, "reuters", null, "Title", "Content");
        var withEmpty = new NewsItem("news-001", PublishedUtc, AvailableUtc, "reuters", [], "Title", "Content");

        Assert.Empty(withNull.Symbols);
        Assert.Empty(withEmpty.Symbols);
        Assert.Equal(withNull.ContentHash, withEmpty.ContentHash);
    }

    [Theory]
    [InlineData("", "reuters", "Title", "Content")]
    [InlineData("news-1", " ", "Title", "Content")]
    [InlineData("news-1", "reuters", "", "Content")]
    [InlineData("news-1", "reuters", "Title", "   ")]
    public void Constructor_RejectsBlankRequiredFields(string id, string source, string title, string content)
    {
        Assert.Throws<ArgumentException>(() => new NewsItem(
            id,
            PublishedUtc,
            AvailableUtc,
            source,
            ["AAPL"],
            title,
            content));
    }

    [Fact]
    public void HasSameContentAs_ThrowsForNull()
    {
        var item = CreateDefault();

        Assert.Throws<ArgumentNullException>(() => item.HasSameContentAs(null!));
    }

    [Fact]
    public void IngestedAtUtc_IsOptionalNormalizedToUtcAndExcludedFromContentHash()
    {
        var withoutIngested = CreateDefault();
        var withIngested = new NewsItem(
            id: "news-001",
            publishedAtUtc: PublishedUtc,
            availableAtUtc: AvailableUtc,
            source: "reuters",
            symbols: ["AAPL", "MSFT"],
            title: "Earnings beat",
            content: "Quarterly results beat expectations.",
            url: "https://example.com/news-001",
            ingestedAtUtc: new DateTimeOffset(2026, 1, 7, 5, 0, 0, TimeSpan.FromHours(-5)));

        Assert.Null(withoutIngested.IngestedAtUtc);
        Assert.NotNull(withIngested.IngestedAtUtc);
        Assert.Equal(TimeSpan.Zero, withIngested.IngestedAtUtc.Value.Offset);
        Assert.Equal(new DateTimeOffset(2026, 1, 7, 10, 0, 0, TimeSpan.Zero).UtcTicks, withIngested.IngestedAtUtc.Value.UtcTicks);
        Assert.Equal(withoutIngested.ContentHash, withIngested.ContentHash);
        Assert.True(withoutIngested.HasSameContentAs(withIngested));
    }

    private static NewsItem CreateDefault() =>
        new(
            id: "news-001",
            publishedAtUtc: PublishedUtc,
            availableAtUtc: AvailableUtc,
            source: "reuters",
            symbols: ["AAPL", "MSFT"],
            title: "Earnings beat",
            content: "Quarterly results beat expectations.",
            url: "https://example.com/news-001");
}
