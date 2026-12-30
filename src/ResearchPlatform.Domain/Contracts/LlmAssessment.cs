using System.Text.Json.Serialization;

namespace ResearchPlatform.Domain.Contracts;

/// <summary>
/// LLM assessment payload DTO matching TDD §4.
/// </summary>
public sealed record LlmAssessment(
    [property: JsonPropertyName("run_id")] Guid RunId,
    [property: JsonPropertyName("symbol")] string Symbol,
    [property: JsonPropertyName("as_of")] string AsOf,
    [property: JsonPropertyName("stance")] string Stance,
    [property: JsonPropertyName("reasons")] IReadOnlyList<string> Reasons,
    [property: JsonPropertyName("source_ids")] IReadOnlyList<string> SourceIds,
    [property: JsonPropertyName("model")] string Model,
    [property: JsonPropertyName("prompt_version")] string PromptVersion,
    [property: JsonPropertyName("cost_usd")] decimal CostUsd,
    [property: JsonPropertyName("status")] string Status,
    [property: JsonPropertyName("endpoint_host")] string? EndpointHost = null,
    [property: JsonPropertyName("input_usd_per_1m")] decimal? InputUsdPer1M = null,
    [property: JsonPropertyName("output_usd_per_1m")] decimal? OutputUsdPer1M = null);
