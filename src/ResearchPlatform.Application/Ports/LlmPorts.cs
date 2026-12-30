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
    DateTimeOffset RecordedAtUtc);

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

public interface ILlmAssessmentProvider
{
    Task<LlmAssessmentResult> AssessAsync(
        Guid runId,
        string symbol,
        DateTimeOffset asOfUtc,
        IReadOnlyList<NewsItem> newsItemsAsOf,
        CancellationToken ct = default);
}
