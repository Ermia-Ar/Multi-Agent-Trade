using ResearchPlatform.Domain.Entities;

namespace ResearchPlatform.Application.Ports;

/// <summary>
/// Read-only view of Kill Switch state (safe for MCP/observability consumers).
/// </summary>
public interface IKillSwitchReader
{
    Task<KillSwitchState> GetKillSwitchStateAsync(CancellationToken ct = default);
    Task<IReadOnlyList<KillSwitchEventRecord>> GetKillSwitchEventsAsync(CancellationToken ct = default);
}

/// <summary>
/// Core-only Kill Switch activation store (cannot reset/clear Kill Switch).
/// </summary>
public interface IKillSwitchStore : IKillSwitchReader
{
    Task ActivateKillSwitchAsync(string triggerType, string reason, string? operatorName = null, CancellationToken ct = default);
}

/// <summary>
/// Operator CLI-only manual reset capability. MUST NEVER be injected into MCP or LLM adapters.
/// </summary>
public interface IManualKillSwitchAdmin : IKillSwitchStore
{
    Task ResetKillSwitchManuallyAsync(string operatorName, string reason, CancellationToken ct = default);
}

public interface IRiskLogRepository
{
    Task AppendTradeIntentAsync(TradeIntent intent, CancellationToken ct = default);
    Task AppendRiskDecisionAsync(RiskDecision decision, CancellationToken ct = default);
    Task<TradeIntent?> GetTradeIntentAsync(Guid intentId, CancellationToken ct = default);
    Task<RiskDecision?> GetRiskDecisionAsync(Guid intentId, CancellationToken ct = default);
    Task<IReadOnlyList<TradeIntent>> GetTradeIntentsForRunAsync(Guid runId, CancellationToken ct = default);
    Task<IReadOnlyList<RiskDecision>> GetRiskDecisionsForRunAsync(Guid runId, CancellationToken ct = default);
}

public interface IOrderRepository
{
    Task AppendOrderAsync(OrderRecord order, CancellationToken ct = default);
    Task<OrderRecord?> GetOrderByIdempotencyKeyAsync(string idempotencyKey, CancellationToken ct = default);
    Task<IReadOnlyList<OrderRecord>> GetOrdersForIntentAsync(Guid intentId, CancellationToken ct = default);
    Task<IReadOnlyList<OrderRecord>> GetAllOrdersAsync(CancellationToken ct = default);
}

public interface IPortfolioRepository
{
    Task<PortfolioAccountRecord> GetOrCreateAccountAsync(string accountId, decimal initialCashUsd, CancellationToken ct = default);
    Task UpdateAccountAsync(PortfolioAccountRecord account, CancellationToken ct = default);
    Task<IReadOnlyList<PositionRecord>> GetPositionsAsync(CancellationToken ct = default);
    Task UpsertPositionAsync(PositionRecord position, CancellationToken ct = default);
}

/// <summary>
/// Simulated paper-trading broker ONLY. Zero real-money or external exchange integrations.
/// </summary>
public interface ISimulatedBroker
{
    Task<IReadOnlyList<PositionRecord>> GetBrokerPositionsAsync(CancellationToken ct = default);
    Task<SimulatedFillResult> SubmitSimulatedOrderAsync(
        string idempotencyKey,
        string symbol,
        OrderSide side,
        decimal quantity,
        decimal executionPrice,
        decimal costBpsPerSide,
        CancellationToken ct = default);
}

public sealed record SimulatedFillResult(
    bool Succeeded,
    decimal? FillPrice,
    decimal FeeUsd,
    string? ErrorMessage);
