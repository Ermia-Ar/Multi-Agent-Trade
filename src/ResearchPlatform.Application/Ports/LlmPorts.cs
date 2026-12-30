using ResearchPlatform.Domain.Contracts;
using ResearchPlatform.Domain.Entities;

namespace ResearchPlatform.Application.Ports;

public sealed record LlmCostLedgerEntry(
    Guid EntryId,
    Guid? RunId,
    string Symbol,
    DateTimeOffset AsOfUtc,
    string Provider,
    string Model,
    string PromptVersion,
    string Status,
    decimal CostUsd,
    bool IsStub,
    DateTimeOffset RecordedAtUtc,
    string? EndpointHost = null,
    decimal? InputUsdPer1M = null,
    decimal? OutputUsdPer1M = null);

public interface ILlmCostRepository
{
    Task AppendCostEntryAsync(LlmCostLedgerEntry entry, CancellationToken ct = default);
    Task<decimal> GetUtcDaySpendAsync(DateOnly utcDate, CancellationToken ct = default);
    Task<decimal> GetUtcMonthSpendAsync(int year, int month, CancellationToken ct = default);
    Task<IReadOnlyList<LlmCostLedgerEntry>> GetRecentEntriesAsync(int limit = 50, CancellationToken ct = default);
}

public sealed record LlmAssessmentResult(
    LlmAssessment Assessment,
    bool IsStub,
    string Provider,
    string? RawOutput);

public sealed record LlmSmokeTestResult(
    bool Ok,
    string Provider,
    string EndpointHost,
    string Model,
    decimal? InputUsdPer1M,
    decimal? OutputUsdPer1M,
    bool QuickBaseUrlVerified,
    bool DeepBaseUrlVerified,
    bool ToolCallingOk,
    string ToolCallingDetail,
    bool StructuredOutputOk,
    string StructuredOutputDetail,
    int InputTokens,
    int OutputTokens,
    decimal CostUsd,
    IReadOnlyList<string> Errors);

public interface ILlmAssessmentProvider
{
    Task<LlmAssessmentResult> AssessAsync(
        Guid runId,
        string symbol,
        DateTimeOffset asOfUtc,
        IReadOnlyList<NewsItem> newsItemsAsOf,
        CancellationToken ct = default);
}
