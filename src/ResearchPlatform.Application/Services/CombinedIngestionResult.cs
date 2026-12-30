using ResearchPlatform.Domain.Entities;

namespace ResearchPlatform.Application.Services;

/// <summary>
/// Combined summary returned when ingesting both market bars and news items.
/// </summary>
public sealed record CombinedIngestionResult(IngestionResult MarketBars, IngestionResult NewsItems);
