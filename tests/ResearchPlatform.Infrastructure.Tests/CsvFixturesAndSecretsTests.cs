using ResearchPlatform.Application.Services;
using ResearchPlatform.Domain.Exceptions;
using ResearchPlatform.Infrastructure.Csv;
using ResearchPlatform.Infrastructure.Secrets;

namespace ResearchPlatform.Infrastructure.Tests;

public sealed class CsvFixturesAndSecretsTests
{
    [Fact]
    public async Task RealCsvFixtures_EndToEndPointInTimeAndRevisionsAndIdempotency()
    {
        var repoRoot = TempSqliteDatabase.FindRepoRoot();
        var barsCsv = Path.Combine(repoRoot, "fixtures", "market_bars.csv");
        var newsCsv = Path.Combine(repoRoot, "fixtures", "news_items.csv");

        using var db = new TempSqliteDatabase();
        await db.InitializeAsync();

        var ingestion = new DataIngestionService(
            new CsvMarketDataProvider(barsCsv),
            new CsvNewsDataProvider(newsCsv),
            db.DataRepository);

        var firstIngest = await ingestion.IngestAllAsync();
        Assert.Equal(13, firstIngest.MarketBars.InsertedCount);
        Assert.Equal(0, firstIngest.MarketBars.SkippedCount);
        Assert.Equal(7, firstIngest.NewsItems.InsertedCount);
        Assert.Equal(0, firstIngest.NewsItems.SkippedCount);

        var asOfJan6 = new DateTimeOffset(2026, 1, 6, 22, 0, 0, TimeSpan.Zero);
        var barsAtJan6 = await db.DataRepository.GetMarketBarsAsOfAsync(asOfJan6);
        var newsAtJan6 = await db.DataRepository.GetNewsItemsAsOfAsync(asOfJan6);

        // Market bar assertions at 2026-01-06T22:00:00Z
        var spyJan5 = Assert.Single(barsAtJan6, b => b.Symbol == "SPY" && b.Date == new DateOnly(2026, 1, 5));
        Assert.Equal(588.50m, spyJan5.Close); // Initial rev, NOT 588.75

        Assert.DoesNotContain(barsAtJan6, b => b.Symbol == "GLD" && b.Date == new DateOnly(2026, 1, 6));
        Assert.Contains(barsAtJan6, b => b.Symbol == "TLT" && b.Date == new DateOnly(2026, 1, 6)); // 17:00-05:00 == 22:00Z
        Assert.Contains(barsAtJan6, b => b.Symbol == "EFA" && b.Date == new DateOnly(2026, 1, 6)); // 16:30-05:00 == 21:30Z

        // News assertions at 2026-01-06T22:00:00Z
        var news001 = Assert.Single(newsAtJan6, n => n.Id == "news-001");
        Assert.Contains("\"consensus\"", news001.Content);
        Assert.Contains(",", news001.Content);

        var news002 = Assert.Single(newsAtJan6, n => n.Id == "news-002");
        Assert.DoesNotContain("Corrected", news002.Title);

        var news003 = Assert.Single(newsAtJan6, n => n.Id == "news-003");
        Assert.Null(news003.Url);

        Assert.DoesNotContain(newsAtJan6, n => n.Id == "news-005"); // late-arriving
        Assert.Contains(newsAtJan6, n => n.Id == "news-006"); // exact boundary 22:00Z

        // At 2026-01-08T15:00:00Z: revisions and late-arriving items are visible.
        var asOfJan8 = new DateTimeOffset(2026, 1, 8, 15, 0, 0, TimeSpan.Zero);
        var barsAtJan8 = await db.DataRepository.GetMarketBarsAsOfAsync(asOfJan8);
        var newsAtJan8 = await db.DataRepository.GetNewsItemsAsOfAsync(asOfJan8);

        var spyJan5Revised = Assert.Single(barsAtJan8, b => b.Symbol == "SPY" && b.Date == new DateOnly(2026, 1, 5));
        Assert.Equal(588.75m, spyJan5Revised.Close);
        Assert.Contains(barsAtJan8, b => b.Symbol == "GLD" && b.Date == new DateOnly(2026, 1, 6));

        var news002Revised = Assert.Single(newsAtJan8, n => n.Id == "news-002");
        Assert.Contains("Corrected", news002Revised.Title);
        Assert.Contains(newsAtJan8, n => n.Id == "news-005");

        // Re-ingesting both real fixtures is completely idempotent.
        var secondIngest = await ingestion.IngestAllAsync();
        Assert.Equal(0, secondIngest.MarketBars.InsertedCount);
        Assert.Equal(13, secondIngest.MarketBars.SkippedCount);
        Assert.Equal(0, secondIngest.NewsItems.InsertedCount);
        Assert.Equal(7, secondIngest.NewsItems.SkippedCount);
    }

    [Fact]
    public async Task MalformedCsvInputs_AreRejectedFailClosed()
    {
        using var dir = new TempDirectory();

        // Missing available_at value in market bars CSV -> InvalidTimestampException
        var missingAvailableAt = dir.WriteFile(
            "bars_missing_ts.csv",
            """
            symbol,date,open,high,low,close,volume,adjusted_close,available_at,source
            SPY,2026-01-06,580,585,579,584,1000,584,,csv
            """);
        await Assert.ThrowsAsync<InvalidTimestampException>(() =>
            new CsvMarketDataProvider(missingAvailableAt).ReadBarsAsync());

        // Naive timestamp without offset or Z -> InvalidTimestampException
        var naiveTimestamp = dir.WriteFile(
            "bars_naive_ts.csv",
            """
            symbol,date,open,high,low,close,volume,adjusted_close,available_at,source
            SPY,2026-01-06,580,585,579,584,1000,584,2026-01-06T22:00:00,csv
            """);
        await Assert.ThrowsAsync<InvalidTimestampException>(() =>
            new CsvMarketDataProvider(naiveTimestamp).ReadBarsAsync());

        // Missing available_at header column -> FormatException
        var missingHeader = dir.WriteFile(
            "bars_missing_header.csv",
            """
            symbol,date,open,high,low,close,volume,adjusted_close,source
            SPY,2026-01-06,580,585,579,584,1000,584,csv
            """);
        await Assert.ThrowsAsync<FormatException>(() =>
            new CsvMarketDataProvider(missingHeader).ReadBarsAsync());

        // Unexpected content_hash column in news CSV -> FormatException
        var unexpectedHashCol = dir.WriteFile(
            "news_with_hash.csv",
            """
            id,published_at,available_at,source,symbols,title,content,url,content_hash
            n1,2026-01-06T20:00:00Z,2026-01-06T21:00:00Z,wire,SPY,Title,Body,,abc123
            """);
        await Assert.ThrowsAsync<FormatException>(() =>
            new CsvNewsDataProvider(unexpectedHashCol).ReadNewsAsync());

        // Unclosed quote -> FormatException
        var unclosedQuote = dir.WriteFile(
            "news_unclosed_quote.csv",
            """
            id,published_at,available_at,source,symbols,title,content,url
            n1,2026-01-06T20:00:00Z,2026-01-06T21:00:00Z,wire,SPY,"Unclosed title,Body,
            """);
        await Assert.ThrowsAsync<FormatException>(() =>
            new CsvNewsDataProvider(unclosedQuote).ReadNewsAsync());

        // Wrong column count -> FormatException
        var wrongColCount = dir.WriteFile(
            "bars_wrong_cols.csv",
            """
            symbol,date,open,high,low,close,volume,adjusted_close,available_at,source
            SPY,2026-01-06,580,585
            """);
        await Assert.ThrowsAsync<FormatException>(() =>
            new CsvMarketDataProvider(wrongColCount).ReadBarsAsync());
    }

    [Fact]
    public void EnvironmentSecretProvider_ReadsSecretsAndNeverLeaksValuesInErrors()
    {
        var varName = $"MAT_TEST_SECRET_{Guid.NewGuid():N}";
        const string sentinel = "dummy-non-sensitive-sentinel-98765";
        var provider = new EnvironmentSecretProvider();

        try
        {
            Assert.Null(provider.GetSecret(varName));
            var missingEx = Assert.Throws<InvalidOperationException>(() => provider.GetRequiredSecret(varName));
            Assert.Contains(varName, missingEx.Message, StringComparison.Ordinal);

            Environment.SetEnvironmentVariable(varName, "   ");
            Assert.Null(provider.GetSecret(varName));
            var whitespaceEx = Assert.Throws<InvalidOperationException>(() => provider.GetRequiredSecret(varName));
            Assert.Contains(varName, whitespaceEx.Message, StringComparison.Ordinal);
            Assert.DoesNotContain(sentinel, whitespaceEx.Message, StringComparison.Ordinal);

            Environment.SetEnvironmentVariable(varName, sentinel);
            Assert.Equal(sentinel, provider.GetSecret(varName));
            Assert.Equal(sentinel, provider.GetRequiredSecret(varName));
        }
        finally
        {
            Environment.SetEnvironmentVariable(varName, null);
        }
    }
}
