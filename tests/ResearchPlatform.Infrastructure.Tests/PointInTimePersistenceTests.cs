using ResearchPlatform.Domain.Entities;

namespace ResearchPlatform.Infrastructure.Tests;

public sealed class PointInTimePersistenceTests
{
    private static readonly DateTimeOffset AsOfUtc = new(2026, 1, 6, 22, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task FutureData_IsCompletelyExcludedFromAllPointInTimeQueriesAndSnapshots()
    {
        using var db = new TempSqliteDatabase();
        await db.InitializeAsync();

        var visibleBar = new MarketBar("SPY", new DateOnly(2026, 1, 6), 580m, 585m, 579m, 584m, 1000, 584m, AsOfUtc, "src");
        var futureBar = new MarketBar("QQQ", new DateOnly(2026, 1, 6), 500m, 505m, 499m, 504m, 1000, 504m, AsOfUtc.AddHours(2), "src");

        var visibleNews = new NewsItem("n-ok", AsOfUtc.AddHours(-1), AsOfUtc, "wire", ["SPY"], "Visible", "Visible body");
        var futureNews = new NewsItem("n-late", AsOfUtc.AddHours(-1), AsOfUtc.AddMinutes(1), "wire", ["QQQ"], "Late", "Late body");

        await db.DataRepository.IngestMarketBarsAsync([visibleBar, futureBar]);
        await db.DataRepository.IngestNewsItemsAsync([visibleNews, futureNews]);

        var bars = await db.DataRepository.GetMarketBarsAsOfAsync(AsOfUtc);
        var news = await db.DataRepository.GetNewsItemsAsOfAsync(AsOfUtc);
        var snapshot = await db.DecisionLogService.FreezeSnapshotAsync(AsOfUtc);
        var (run, runSnapshot) = await db.DecisionLogService.StartDecisionRunAsync(AsOfUtc, "v1", "cfg1", "{}");

        Assert.Single(bars);
        Assert.Equal("SPY", bars[0].Symbol);
        Assert.Single(news);
        Assert.Equal("n-ok", news[0].Id);

        Assert.Single(snapshot.MarketBars);
        Assert.Equal("SPY", snapshot.MarketBars[0].Symbol);
        Assert.Single(snapshot.NewsItems);
        Assert.Equal("n-ok", snapshot.NewsItems[0].Id);

        Assert.Equal(snapshot.SnapshotHash, runSnapshot.SnapshotHash);
        Assert.Equal(snapshot.SnapshotHash, run.InputSnapshotHash);
        Assert.Single(runSnapshot.MarketBars);
        Assert.Single(runSnapshot.NewsItems);
    }

    [Fact]
    public async Task BoundaryAndOffsetPrecision_IncludesExactMatchAndExcludesOneTickLater()
    {
        using var db = new TempSqliteDatabase();
        await db.InitializeAsync();

        var exactMinus5 = new DateTimeOffset(2026, 1, 6, 17, 0, 0, TimeSpan.FromHours(-5)); // == 22:00:00Z
        var oneTickAfterMinus5 = exactMinus5.AddTicks(1); // == 22:00:00.0000001Z

        var exactBar = new MarketBar("TLT", new DateOnly(2026, 1, 6), 88m, 89m, 87m, 88.5m, 100, 88.5m, exactMinus5, "src");
        var lateBar = new MarketBar("GLD", new DateOnly(2026, 1, 6), 240m, 242m, 239m, 241m, 100, 241m, oneTickAfterMinus5, "src");

        var exactNews = new NewsItem("n-exact", AsOfUtc.AddMinutes(-5), exactMinus5, "wire", ["TLT"], "Exact", "Body");
        var lateNews = new NewsItem("n-late", AsOfUtc.AddMinutes(-5), oneTickAfterMinus5, "wire", ["GLD"], "Late", "Body");

        await db.DataRepository.IngestMarketBarsAsync([exactBar, lateBar]);
        await db.DataRepository.IngestNewsItemsAsync([exactNews, lateNews]);

        var bars = await db.DataRepository.GetMarketBarsAsOfAsync(exactMinus5);
        var news = await db.DataRepository.GetNewsItemsAsOfAsync(AsOfUtc);

        Assert.Single(bars);
        Assert.Equal("TLT", bars[0].Symbol);
        Assert.Single(news);
        Assert.Equal("n-exact", news[0].Id);
    }

    [Fact]
    public async Task MarketBarRevisions_SelectOnlyLatestRevisionAvailableAsOf()
    {
        using var db = new TempSqliteDatabase();
        await db.InitializeAsync();

        var t1 = new DateTimeOffset(2026, 1, 5, 22, 0, 0, TimeSpan.Zero);
        var t2 = new DateTimeOffset(2026, 1, 7, 13, 0, 0, TimeSpan.Zero);

        var rev1 = new MarketBar("SPY", new DateOnly(2026, 1, 5), 586m, 589m, 585m, 588.50m, 1000, 588.50m, t1, "src");
        var rev2 = new MarketBar("SPY", new DateOnly(2026, 1, 5), 586m, 589m, 585m, 588.75m, 1050, 588.75m, t2, "src");

        await db.DataRepository.IngestMarketBarsAsync([rev1, rev2]);

        var atT1 = await db.DataRepository.GetMarketBarsAsOfAsync(t1);
        var between = await db.DataRepository.GetMarketBarsAsOfAsync(t1.AddHours(12));
        var atT2 = await db.DataRepository.GetMarketBarsAsOfAsync(t2);

        Assert.Single(atT1);
        Assert.Equal(588.50m, atT1[0].Close);
        Assert.Single(between);
        Assert.Equal(588.50m, between[0].Close);
        Assert.Single(atT2);
        Assert.Equal(588.75m, atT2[0].Close);
        Assert.Equal(1050, atT2[0].Volume);
    }

    [Fact]
    public async Task NewsRevisions_SymbolRemovalDoesNotResurrectEarlierRevision()
    {
        using var db = new TempSqliteDatabase();
        await db.InitializeAsync();

        var t1 = new DateTimeOffset(2026, 1, 5, 20, 0, 0, TimeSpan.Zero);
        var t2 = new DateTimeOffset(2026, 1, 6, 20, 0, 0, TimeSpan.Zero);

        var rev1 = new NewsItem("news-rev", t1.AddMinutes(-10), t1, "wire", ["SPY"], "Initial", "Tagged SPY");
        var rev2 = new NewsItem("news-rev", t1.AddMinutes(-10), t2, "wire", ["TLT"], "Corrected", "Re-tagged TLT only");

        await db.DataRepository.IngestNewsItemsAsync([rev1, rev2]);

        var spyAtT1 = await db.DataRepository.GetNewsItemsAsOfAsync(t1, symbols: ["SPY"]);
        Assert.Single(spyAtT1);
        Assert.Equal("Initial", spyAtT1[0].Title);

        var spyAtT2 = await db.DataRepository.GetNewsItemsAsOfAsync(t2, symbols: ["SPY"]);
        Assert.Empty(spyAtT2);

        var tltAtT2 = await db.DataRepository.GetNewsItemsAsOfAsync(t2, symbols: ["TLT"]);
        Assert.Single(tltAtT2);
        Assert.Equal("Corrected", tltAtT2[0].Title);
    }

    [Fact]
    public async Task NewsRevisions_PublishedFromFilterAppliesAfterLatestRevisionSelection()
    {
        using var db = new TempSqliteDatabase();
        await db.InitializeAsync();

        var t1 = new DateTimeOffset(2026, 1, 5, 20, 0, 0, TimeSpan.Zero);
        var t2 = new DateTimeOffset(2026, 1, 6, 20, 0, 0, TimeSpan.Zero);
        var filterFrom = new DateTimeOffset(2026, 1, 5, 19, 0, 0, TimeSpan.Zero);

        // Rev 1 has published_at AFTER filterFrom; Rev 2 corrects published_at to BEFORE filterFrom.
        var rev1 = new NewsItem("news-pub", new DateTimeOffset(2026, 1, 5, 19, 30, 0, TimeSpan.Zero), t1, "wire", ["SPY"], "Rev 1", "Body 1");
        var rev2 = new NewsItem("news-pub", new DateTimeOffset(2026, 1, 5, 18, 0, 0, TimeSpan.Zero), t2, "wire", ["SPY"], "Rev 2", "Body 2");

        await db.DataRepository.IngestNewsItemsAsync([rev1, rev2]);

        var atT1 = await db.DataRepository.GetNewsItemsAsOfAsync(t1, publishedFromUtc: filterFrom);
        Assert.Single(atT1);
        Assert.Equal("Rev 1", atT1[0].Title);

        var atT2 = await db.DataRepository.GetNewsItemsAsOfAsync(t2, publishedFromUtc: filterFrom);
        Assert.Empty(atT2);
    }
}
