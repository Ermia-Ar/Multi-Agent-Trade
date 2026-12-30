using ResearchPlatform.Domain.Entities;

namespace ResearchPlatform.Application.Ports;

/// <summary>
/// Port for reading daily market bar revisions from an external or fixture source.
/// </summary>
public interface IMarketDataProvider
{
    Task<IReadOnlyList<MarketBar>> ReadBarsAsync(CancellationToken ct = default);
}
