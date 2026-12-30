using System.Text.Json.Serialization;

namespace ResearchPlatform.Domain.Contracts;

/// <summary>
/// Quantitative strategy signal payload DTO matching TDD §4.
/// </summary>
public sealed record QuantSignal(
    [property: JsonPropertyName("run_id")] Guid RunId,
    [property: JsonPropertyName("symbol")] string Symbol,
    [property: JsonPropertyName("as_of")] string AsOf,
    [property: JsonPropertyName("action")] string Action,
    [property: JsonPropertyName("score")] double Score,
    [property: JsonPropertyName("horizon_days")] int HorizonDays,
    [property: JsonPropertyName("strategy_version")] string StrategyVersion);
