using System.Text.Json.Serialization;
using ResearchPlatform.Domain.Common;

namespace ResearchPlatform.Domain.Entities;

/// <summary>
/// TDD §4 TradeIntent payload plus risk-sizing metadata persisted append-only.
/// </summary>
public sealed class TradeIntent
{
    public Guid IntentId { get; }
    public Guid RunId { get; }
    public string Symbol { get; }
    public decimal CurrentWeight { get; }
    public decimal TargetWeight { get; }
    public decimal? StopDistancePct { get; }
    public decimal? StopPrice { get; }
    public string Reason { get; }
    public DateTimeOffset CreatedAtUtc { get; }

    public TradeIntent(
        Guid intentId,
        Guid runId,
        string symbol,
        decimal currentWeight,
        decimal targetWeight,
        decimal? stopDistancePct,
        decimal? stopPrice,
        string reason,
        DateTimeOffset createdAtUtc)
    {
        if (intentId == Guid.Empty)
        {
            throw new ArgumentException("IntentId cannot be empty.", nameof(intentId));
        }

        if (runId == Guid.Empty)
        {
            throw new ArgumentException("RunId cannot be empty.", nameof(runId));
        }

        if (string.IsNullOrWhiteSpace(symbol))
        {
            throw new ArgumentException("Symbol cannot be null, empty, or whitespace.", nameof(symbol));
        }

        if (string.IsNullOrWhiteSpace(reason))
        {
            throw new ArgumentException("Reason cannot be null, empty, or whitespace.", nameof(reason));
        }

        IntentId = intentId;
        RunId = runId;
        Symbol = symbol.Trim().ToUpperInvariant();
        CurrentWeight = currentWeight;
        TargetWeight = targetWeight;
        StopDistancePct = stopDistancePct;
        StopPrice = stopPrice;
        Reason = reason.Trim();
        CreatedAtUtc = UtcTimestamp.NormalizeUtc(createdAtUtc);
    }
}

/// <summary>
/// TDD §4 RiskDecision contract persisted append-only per <see cref="TradeIntent"/>.
/// </summary>
public sealed class RiskDecision
{
    [JsonPropertyName("intent_id")]
    public Guid IntentId { get; }

    [JsonPropertyName("approved")]
    public bool Approved { get; }

    [JsonPropertyName("approved_weight")]
    public decimal ApprovedWeight { get; }

    [JsonPropertyName("violated_rules")]
    public IReadOnlyList<string> ViolatedRules { get; }

    public DateTimeOffset DecidedAtUtc { get; }

    public RiskDecision(
        Guid intentId,
        bool approved,
        decimal approvedWeight,
        IEnumerable<string>? violatedRules,
        DateTimeOffset decidedAtUtc)
    {
        if (intentId == Guid.Empty)
        {
            throw new ArgumentException("IntentId cannot be empty.", nameof(intentId));
        }

        IntentId = intentId;
        Approved = approved;
        ApprovedWeight = approvedWeight;
        ViolatedRules = Array.AsReadOnly(
            (violatedRules ?? Array.Empty<string>())
            .Where(r => !string.IsNullOrWhiteSpace(r))
            .Select(r => r.Trim())
            .ToArray());
        DecidedAtUtc = UtcTimestamp.NormalizeUtc(decidedAtUtc);
    }
}

public enum OrderSide
{
    Buy = 0,
    Sell = 1
}

public enum OrderStatus
{
    Filled = 0,
    Failed = 1,
    Rejected = 2
}

public sealed class OrderRecord
{
    public Guid OrderId { get; }
    public string IdempotencyKey { get; }
    public Guid IntentId { get; }
    public string Symbol { get; }
    public OrderSide Side { get; }
    public decimal Quantity { get; }
    public decimal ExpectedPrice { get; }
    public decimal? FillPrice { get; }
    public decimal FeeUsd { get; }
    public OrderStatus Status { get; }
    public string? ErrorMessage { get; }
    public DateTimeOffset CreatedAtUtc { get; }

    public OrderRecord(
        Guid orderId,
        string idempotencyKey,
        Guid intentId,
        string symbol,
        OrderSide side,
        decimal quantity,
        decimal expectedPrice,
        decimal? fillPrice,
        decimal feeUsd,
        OrderStatus status,
        string? errorMessage,
        DateTimeOffset createdAtUtc)
    {
        if (orderId == Guid.Empty)
        {
            throw new ArgumentException("OrderId cannot be empty.", nameof(orderId));
        }

        if (string.IsNullOrWhiteSpace(idempotencyKey))
        {
            throw new ArgumentException("IdempotencyKey cannot be blank.", nameof(idempotencyKey));
        }

        if (intentId == Guid.Empty)
        {
            throw new ArgumentException("IntentId cannot be empty.", nameof(intentId));
        }

        if (string.IsNullOrWhiteSpace(symbol))
        {
            throw new ArgumentException("Symbol cannot be blank.", nameof(symbol));
        }

        if (quantity < 0m)
        {
            throw new ArgumentOutOfRangeException(nameof(quantity), quantity, "Quantity cannot be negative.");
        }

        if (expectedPrice <= 0m)
        {
            throw new ArgumentOutOfRangeException(nameof(expectedPrice), expectedPrice, "ExpectedPrice must be positive.");
        }

        if (feeUsd < 0m)
        {
            throw new ArgumentOutOfRangeException(nameof(feeUsd), feeUsd, "FeeUsd cannot be negative.");
        }

        OrderId = orderId;
        IdempotencyKey = idempotencyKey.Trim();
        IntentId = intentId;
        Symbol = symbol.Trim().ToUpperInvariant();
        Side = side;
        Quantity = quantity;
        ExpectedPrice = expectedPrice;
        FillPrice = fillPrice;
        FeeUsd = feeUsd;
        Status = status;
        ErrorMessage = string.IsNullOrWhiteSpace(errorMessage) ? null : errorMessage;
        CreatedAtUtc = UtcTimestamp.NormalizeUtc(createdAtUtc);
    }

    public static string BuildIdempotencyKey(Guid runId, Guid intentId, string symbol, OrderSide side) =>
        $"{runId:D}:{intentId:D}:{symbol.Trim().ToUpperInvariant()}:{side.ToString().ToUpperInvariant()}";
}

public sealed record PositionRecord(
    string Symbol,
    decimal Quantity,
    decimal AveragePrice,
    decimal? StopPrice,
    DateTimeOffset UpdatedAtUtc);

public sealed record PortfolioAccountRecord(
    string AccountId,
    decimal CashUsd,
    decimal PeakEquityUsd,
    int ConsecutiveExecutionErrors,
    DateTimeOffset UpdatedAtUtc);

public sealed record PortfolioSnapshot(
    string AccountId,
    decimal CashUsd,
    decimal EquityUsd,
    decimal PeakEquityUsd,
    decimal Drawdown,
    int ConsecutiveExecutionErrors,
    bool KillSwitchActive,
    string? KillSwitchReason,
    IReadOnlyList<PositionRecord> Positions,
    DateTimeOffset AsOfUtc);

public sealed record KillSwitchEventRecord(
    Guid EventId,
    string Action,
    string TriggerType,
    string Reason,
    string? OperatorName,
    DateTimeOffset OccurredAtUtc);

public sealed record KillSwitchState(
    bool IsActive,
    string? TriggerType,
    string? Reason,
    DateTimeOffset? ChangedAtUtc,
    string? OperatorName);

public sealed record ReconciliationResult(
    bool IsMatched,
    IReadOnlyList<string> Mismatches);
