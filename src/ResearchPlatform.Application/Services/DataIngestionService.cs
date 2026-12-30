using ResearchPlatform.Application.Ports;
using ResearchPlatform.Domain.Entities;

namespace ResearchPlatform.Application.Services;

/// <summary>
/// Orchestrates append-only idempotent ingestion from configured market bar and news providers.
/// </summary>
public sealed class DataIngestionService
{
    private readonly IMarketDataProvider _marketDataProvider;
    private readonly INewsDataProvider _newsDataProvider;
    private readonly IPointInTimeDataRepository _dataRepository;

    public DataIngestionService(
        IMarketDataProvider marketDataProvider,
        INewsDataProvider newsDataProvider,
        IPointInTimeDataRepository dataRepository)
    {
        ArgumentNullException.ThrowIfNull(marketDataProvider);
        ArgumentNullException.ThrowIfNull(newsDataProvider);
        ArgumentNullException.ThrowIfNull(dataRepository);

        _marketDataProvider = marketDataProvider;
        _newsDataProvider = newsDataProvider;
        _dataRepository = dataRepository;
    }

    public async Task<IngestionResult> IngestMarketBarsAsync(CancellationToken ct = default)
    {
        var bars = await _marketDataProvider.ReadBarsAsync(ct).ConfigureAwait(false);
        return await _dataRepository.IngestMarketBarsAsync(bars, ct).ConfigureAwait(false);
    }

    public async Task<IngestionResult> IngestNewsAsync(CancellationToken ct = default)
    {
        var items = await _newsDataProvider.ReadNewsAsync(ct).ConfigureAwait(false);
        return await _dataRepository.IngestNewsItemsAsync(items, ct).ConfigureAwait(false);
    }

    public async Task<CombinedIngestionResult> IngestAllAsync(CancellationToken ct = default)
    {
        var marketBarsResult = await IngestMarketBarsAsync(ct).ConfigureAwait(false);
        var newsItemsResult = await IngestNewsAsync(ct).ConfigureAwait(false);
        return new CombinedIngestionResult(marketBarsResult, newsItemsResult);
    }
}
