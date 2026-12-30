using ResearchPlatform.Application.Services;
using ResearchPlatform.Domain.Entities;

namespace ResearchPlatform.Application.Tests;

public sealed class DataIngestionServiceTests
{
    private static readonly DateTimeOffset AvailableUtc = new(2026, 1, 6, 22, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task IngestMarketBarsAsync_ReadsFromProviderAndForwardsToRepository()
    {
        var bar = new MarketBar("AAPL", new DateOnly(2026, 1, 6), 100m, 105m, 99m, 104m, 1000, 104m, AvailableUtc, "csv");
        var marketProvider = new FakeMarketDataProvider { BarsToReturn = [bar] };
        var newsProvider = new FakeNewsDataProvider();
        var repo = new FakePointInTimeDataRepository { MarketBarIngestionResult = new IngestionResult(1, 2) };
        var service = new DataIngestionService(marketProvider, newsProvider, repo);

        var result = await service.IngestMarketBarsAsync();

        Assert.Equal(1, marketProvider.CallCount);
        Assert.Equal(0, newsProvider.CallCount);
        Assert.Same(marketProvider.BarsToReturn, repo.LastIngestedBars);
        Assert.Equal(new IngestionResult(1, 2), result);
    }

    [Fact]
    public async Task IngestNewsAsync_ReadsFromProviderAndForwardsToRepository()
    {
        var item = new NewsItem("n-1", AvailableUtc.AddMinutes(-5), AvailableUtc, "wire", ["AAPL"], "Title", "Body");
        var marketProvider = new FakeMarketDataProvider();
        var newsProvider = new FakeNewsDataProvider { NewsToReturn = [item] };
        var repo = new FakePointInTimeDataRepository { NewsIngestionResult = new IngestionResult(3, 1) };
        var service = new DataIngestionService(marketProvider, newsProvider, repo);

        var result = await service.IngestNewsAsync();

        Assert.Equal(0, marketProvider.CallCount);
        Assert.Equal(1, newsProvider.CallCount);
        Assert.Same(newsProvider.NewsToReturn, repo.LastIngestedNews);
        Assert.Equal(new IngestionResult(3, 1), result);
    }

    [Fact]
    public async Task IngestAllAsync_IngestsBothBarsAndNewsAndReturnsCombinedResult()
    {
        var bar = new MarketBar("MSFT", new DateOnly(2026, 1, 6), 200m, 210m, 198m, 208m, 5000, 208m, AvailableUtc, "csv");
        var item = new NewsItem("n-2", AvailableUtc.AddMinutes(-10), AvailableUtc, "wire", ["MSFT"], "Title", "Body");
        var marketProvider = new FakeMarketDataProvider { BarsToReturn = [bar] };
        var newsProvider = new FakeNewsDataProvider { NewsToReturn = [item] };
        var repo = new FakePointInTimeDataRepository
        {
            MarketBarIngestionResult = new IngestionResult(1, 0),
            NewsIngestionResult = new IngestionResult(1, 4)
        };
        var service = new DataIngestionService(marketProvider, newsProvider, repo);

        var combined = await service.IngestAllAsync();

        Assert.Equal(1, marketProvider.CallCount);
        Assert.Equal(1, newsProvider.CallCount);
        Assert.Same(marketProvider.BarsToReturn, repo.LastIngestedBars);
        Assert.Same(newsProvider.NewsToReturn, repo.LastIngestedNews);
        Assert.Equal(new IngestionResult(1, 0), combined.MarketBars);
        Assert.Equal(new IngestionResult(1, 4), combined.NewsItems);
    }

    [Fact]
    public void Constructor_RejectsNullDependencies()
    {
        var marketProvider = new FakeMarketDataProvider();
        var newsProvider = new FakeNewsDataProvider();
        var repo = new FakePointInTimeDataRepository();

        Assert.Throws<ArgumentNullException>(() => new DataIngestionService(null!, newsProvider, repo));
        Assert.Throws<ArgumentNullException>(() => new DataIngestionService(marketProvider, null!, repo));
        Assert.Throws<ArgumentNullException>(() => new DataIngestionService(marketProvider, newsProvider, null!));
    }
}
