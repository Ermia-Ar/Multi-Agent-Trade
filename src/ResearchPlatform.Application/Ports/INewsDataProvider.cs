using ResearchPlatform.Domain.Entities;

namespace ResearchPlatform.Application.Ports;

/// <summary>
/// Port for reading news item revisions from an external or fixture source.
/// </summary>
public interface INewsDataProvider
{
    Task<IReadOnlyList<NewsItem>> ReadNewsAsync(CancellationToken ct = default);
}
