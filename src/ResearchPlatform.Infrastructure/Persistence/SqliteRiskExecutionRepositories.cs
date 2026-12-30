using System.Globalization;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using ResearchPlatform.Application.Ports;
using ResearchPlatform.Domain.Common;
using ResearchPlatform.Domain.Entities;

namespace ResearchPlatform.Infrastructure.Persistence;

public sealed class SqliteKillSwitchRepository : IManualKillSwitchAdmin
{
    private readonly SqliteConnectionFactory _connectionFactory;
    private readonly TimeProvider _timeProvider;

    public SqliteKillSwitchRepository(SqliteConnectionFactory connectionFactory, TimeProvider? timeProvider = null)
    {
        ArgumentNullException.ThrowIfNull(connectionFactory);
        _connectionFactory = connectionFactory;
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    public async Task<KillSwitchState> GetKillSwitchStateAsync(CancellationToken ct = default)
    {
        var events = await GetKillSwitchEventsAsync(ct).ConfigureAwait(false);
        if (events.Count == 0)
        {
            return new KillSwitchState(false, null, null, null, null);
        }

        var latest = events[^1];
        var isActive = !string.Equals(latest.Action, "MANUAL_RESET", StringComparison.Ordinal);
        return new KillSwitchState(isActive, latest.TriggerType, latest.Reason, latest.OccurredAtUtc, latest.OperatorName);
    }

    public async Task<IReadOnlyList<KillSwitchEventRecord>> GetKillSwitchEventsAsync(CancellationToken ct = default)
    {
        await using var connection = await _connectionFactory.CreateOpenConnectionAsync(ct).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT event_id, action, trigger_type, reason, operator_name, occurred_at
            FROM kill_switch_events
            ORDER BY occurred_at ASC, rowid ASC;
            """;

        var list = new List<KillSwitchEventRecord>();
        await using var reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            list.Add(new KillSwitchEventRecord(
                Guid.ParseExact(reader.GetString(0), "D"),
                reader.GetString(1),
                reader.GetString(2),
                reader.GetString(3),
                reader.IsDBNull(4) ? null : reader.GetString(4),
                UtcTimestamp.ParseExplicitOffsetUtc(reader.GetString(5))));
        }

        return list;
    }

    public Task ActivateKillSwitchAsync(string triggerType, string reason, string? operatorName = null, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(triggerType))
        {
            throw new ArgumentException("TriggerType cannot be blank.", nameof(triggerType));
        }

        if (string.IsNullOrWhiteSpace(reason))
        {
            throw new ArgumentException("Reason cannot be blank.", nameof(reason));
        }

        return AppendEventAsync("ACTIVATE", triggerType.Trim(), reason.Trim(), operatorName, ct);
    }

    public Task ResetKillSwitchManuallyAsync(string operatorName, string reason, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(operatorName))
        {
            throw new ArgumentException("OperatorName is required for manual Kill Switch reset.", nameof(operatorName));
        }

        if (string.IsNullOrWhiteSpace(reason))
        {
            throw new ArgumentException("Reason is required for manual Kill Switch reset.", nameof(reason));
        }

        return AppendEventAsync("MANUAL_RESET", "MANUAL_OPERATOR_RESET", reason.Trim(), operatorName.Trim(), ct);
    }

    private async Task AppendEventAsync(
        string action,
        string triggerType,
        string reason,
        string? operatorName,
        CancellationToken ct)
    {
        await using var connection = await _connectionFactory.CreateOpenConnectionAsync(ct).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO kill_switch_events (event_id, action, trigger_type, reason, operator_name, occurred_at)
            VALUES (@event_id, @action, @trigger_type, @reason, @operator_name, @occurred_at);
            """;
        command.Parameters.AddWithValue("@event_id", Guid.NewGuid().ToString("D"));
        command.Parameters.AddWithValue("@action", action);
        command.Parameters.AddWithValue("@trigger_type", triggerType);
        command.Parameters.AddWithValue("@reason", reason);
        command.Parameters.AddWithValue("@operator_name", string.IsNullOrWhiteSpace(operatorName) ? DBNull.Value : operatorName.Trim());
        command.Parameters.AddWithValue("@occurred_at", UtcTimestamp.FormatCanonicalUtc(_timeProvider.GetUtcNow()));
        await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }
}

public sealed class SqliteRiskLogRepository : IRiskLogRepository
{
    private readonly SqliteConnectionFactory _connectionFactory;

    public SqliteRiskLogRepository(SqliteConnectionFactory connectionFactory)
    {
        ArgumentNullException.ThrowIfNull(connectionFactory);
        _connectionFactory = connectionFactory;
    }

    public async Task AppendTradeIntentAsync(TradeIntent intent, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(intent);
        await using var connection = await _connectionFactory.CreateOpenConnectionAsync(ct).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO trade_intents (
                intent_id, run_id, symbol, current_weight, target_weight,
                stop_distance_pct, stop_price, reason, created_at
            )
            VALUES (
                @intent_id, @run_id, @symbol, @current_weight, @target_weight,
                @stop_distance_pct, @stop_price, @reason, @created_at
            );
            """;
        command.Parameters.AddWithValue("@intent_id", intent.IntentId.ToString("D"));
        command.Parameters.AddWithValue("@run_id", intent.RunId.ToString("D"));
        command.Parameters.AddWithValue("@symbol", intent.Symbol);
        command.Parameters.AddWithValue("@current_weight", intent.CurrentWeight.ToString(CultureInfo.InvariantCulture));
        command.Parameters.AddWithValue("@target_weight", intent.TargetWeight.ToString(CultureInfo.InvariantCulture));
        command.Parameters.AddWithValue("@stop_distance_pct", intent.StopDistancePct.HasValue ? intent.StopDistancePct.Value.ToString(CultureInfo.InvariantCulture) : DBNull.Value);
        command.Parameters.AddWithValue("@stop_price", intent.StopPrice.HasValue ? intent.StopPrice.Value.ToString(CultureInfo.InvariantCulture) : DBNull.Value);
        command.Parameters.AddWithValue("@reason", intent.Reason);
        command.Parameters.AddWithValue("@created_at", UtcTimestamp.FormatCanonicalUtc(intent.CreatedAtUtc));
        await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    public async Task AppendRiskDecisionAsync(RiskDecision decision, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(decision);
        await using var connection = await _connectionFactory.CreateOpenConnectionAsync(ct).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO risk_decisions (intent_id, approved, approved_weight, violated_rules_json, decided_at)
            VALUES (@intent_id, @approved, @approved_weight, @violated_rules_json, @decided_at);
            """;
        command.Parameters.AddWithValue("@intent_id", decision.IntentId.ToString("D"));
        command.Parameters.AddWithValue("@approved", decision.Approved ? 1L : 0L);
        command.Parameters.AddWithValue("@approved_weight", decision.ApprovedWeight.ToString(CultureInfo.InvariantCulture));
        command.Parameters.AddWithValue("@violated_rules_json", JsonSerializer.Serialize(decision.ViolatedRules));
        command.Parameters.AddWithValue("@decided_at", UtcTimestamp.FormatCanonicalUtc(decision.DecidedAtUtc));
        await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    public async Task<TradeIntent?> GetTradeIntentAsync(Guid intentId, CancellationToken ct = default)
    {
        await using var connection = await _connectionFactory.CreateOpenConnectionAsync(ct).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT intent_id, run_id, symbol, current_weight, target_weight,
                   stop_distance_pct, stop_price, reason, created_at
            FROM trade_intents WHERE intent_id = @intent_id;
            """;
        command.Parameters.AddWithValue("@intent_id", intentId.ToString("D"));
        await using var reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        return await reader.ReadAsync(ct).ConfigureAwait(false) ? ReadIntent(reader) : null;
    }

    public async Task<RiskDecision?> GetRiskDecisionAsync(Guid intentId, CancellationToken ct = default)
    {
        await using var connection = await _connectionFactory.CreateOpenConnectionAsync(ct).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT intent_id, approved, approved_weight, violated_rules_json, decided_at
            FROM risk_decisions WHERE intent_id = @intent_id;
            """;
        command.Parameters.AddWithValue("@intent_id", intentId.ToString("D"));
        await using var reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        return await reader.ReadAsync(ct).ConfigureAwait(false) ? ReadDecision(reader) : null;
    }

    public async Task<IReadOnlyList<TradeIntent>> GetTradeIntentsForRunAsync(Guid runId, CancellationToken ct = default)
    {
        await using var connection = await _connectionFactory.CreateOpenConnectionAsync(ct).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT intent_id, run_id, symbol, current_weight, target_weight,
                   stop_distance_pct, stop_price, reason, created_at
            FROM trade_intents WHERE run_id = @run_id ORDER BY created_at ASC, symbol ASC;
            """;
        command.Parameters.AddWithValue("@run_id", runId.ToString("D"));
        var list = new List<TradeIntent>();
        await using var reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            list.Add(ReadIntent(reader));
        }

        return list;
    }

    public async Task<IReadOnlyList<RiskDecision>> GetRiskDecisionsForRunAsync(Guid runId, CancellationToken ct = default)
    {
        await using var connection = await _connectionFactory.CreateOpenConnectionAsync(ct).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT rd.intent_id, rd.approved, rd.approved_weight, rd.violated_rules_json, rd.decided_at
            FROM risk_decisions rd
            INNER JOIN trade_intents ti ON ti.intent_id = rd.intent_id
            WHERE ti.run_id = @run_id
            ORDER BY rd.decided_at ASC, ti.symbol ASC;
            """;
        command.Parameters.AddWithValue("@run_id", runId.ToString("D"));
        var list = new List<RiskDecision>();
        await using var reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            list.Add(ReadDecision(reader));
        }

        return list;
    }

    private static TradeIntent ReadIntent(SqliteDataReader r) => new(
        Guid.ParseExact(r.GetString(0), "D"),
        Guid.ParseExact(r.GetString(1), "D"),
        r.GetString(2),
        decimal.Parse(r.GetString(3), CultureInfo.InvariantCulture),
        decimal.Parse(r.GetString(4), CultureInfo.InvariantCulture),
        r.IsDBNull(5) ? null : decimal.Parse(r.GetString(5), CultureInfo.InvariantCulture),
        r.IsDBNull(6) ? null : decimal.Parse(r.GetString(6), CultureInfo.InvariantCulture),
        r.GetString(7),
        UtcTimestamp.ParseExplicitOffsetUtc(r.GetString(8)));

    private static RiskDecision ReadDecision(SqliteDataReader r) => new(
        Guid.ParseExact(r.GetString(0), "D"),
        r.GetInt64(1) != 0L,
        decimal.Parse(r.GetString(2), CultureInfo.InvariantCulture),
        JsonSerializer.Deserialize<string[]>(r.GetString(3)) ?? Array.Empty<string>(),
        UtcTimestamp.ParseExplicitOffsetUtc(r.GetString(4)));
}

public sealed class SqliteOrderRepository : IOrderRepository
{
    private readonly SqliteConnectionFactory _connectionFactory;

    public SqliteOrderRepository(SqliteConnectionFactory connectionFactory)
    {
        ArgumentNullException.ThrowIfNull(connectionFactory);
        _connectionFactory = connectionFactory;
    }

    public async Task AppendOrderAsync(OrderRecord order, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(order);
        await using var connection = await _connectionFactory.CreateOpenConnectionAsync(ct).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO orders (
                order_id, idempotency_key, intent_id, symbol, side, quantity,
                expected_price, fill_price, fee_usd, status, error_message, created_at
            )
            VALUES (
                @order_id, @idempotency_key, @intent_id, @symbol, @side, @quantity,
                @expected_price, @fill_price, @fee_usd, @status, @error_message, @created_at
            );
            """;
        command.Parameters.AddWithValue("@order_id", order.OrderId.ToString("D"));
        command.Parameters.AddWithValue("@idempotency_key", order.IdempotencyKey);
        command.Parameters.AddWithValue("@intent_id", order.IntentId.ToString("D"));
        command.Parameters.AddWithValue("@symbol", order.Symbol);
        command.Parameters.AddWithValue("@side", order.Side.ToString());
        command.Parameters.AddWithValue("@quantity", order.Quantity.ToString(CultureInfo.InvariantCulture));
        command.Parameters.AddWithValue("@expected_price", order.ExpectedPrice.ToString(CultureInfo.InvariantCulture));
        command.Parameters.AddWithValue("@fill_price", order.FillPrice.HasValue ? order.FillPrice.Value.ToString(CultureInfo.InvariantCulture) : DBNull.Value);
        command.Parameters.AddWithValue("@fee_usd", order.FeeUsd.ToString(CultureInfo.InvariantCulture));
        command.Parameters.AddWithValue("@status", order.Status.ToString());
        command.Parameters.AddWithValue("@error_message", (object?)order.ErrorMessage ?? DBNull.Value);
        command.Parameters.AddWithValue("@created_at", UtcTimestamp.FormatCanonicalUtc(order.CreatedAtUtc));
        await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    public async Task<OrderRecord?> GetOrderByIdempotencyKeyAsync(string idempotencyKey, CancellationToken ct = default)
    {
        await using var connection = await _connectionFactory.CreateOpenConnectionAsync(ct).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT order_id, idempotency_key, intent_id, symbol, side, quantity,
                   expected_price, fill_price, fee_usd, status, error_message, created_at
            FROM orders WHERE idempotency_key = @key;
            """;
        command.Parameters.AddWithValue("@key", idempotencyKey);
        await using var reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        return await reader.ReadAsync(ct).ConfigureAwait(false) ? ReadOrder(reader) : null;
    }

    public async Task<IReadOnlyList<OrderRecord>> GetOrdersForIntentAsync(Guid intentId, CancellationToken ct = default)
    {
        await using var connection = await _connectionFactory.CreateOpenConnectionAsync(ct).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT order_id, idempotency_key, intent_id, symbol, side, quantity,
                   expected_price, fill_price, fee_usd, status, error_message, created_at
            FROM orders WHERE intent_id = @intent_id ORDER BY created_at ASC;
            """;
        command.Parameters.AddWithValue("@intent_id", intentId.ToString("D"));
        return await ReadAllAsync(command, ct).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<OrderRecord>> GetAllOrdersAsync(CancellationToken ct = default)
    {
        await using var connection = await _connectionFactory.CreateOpenConnectionAsync(ct).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT order_id, idempotency_key, intent_id, symbol, side, quantity,
                   expected_price, fill_price, fee_usd, status, error_message, created_at
            FROM orders ORDER BY created_at ASC;
            """;
        return await ReadAllAsync(command, ct).ConfigureAwait(false);
    }

    private static async Task<IReadOnlyList<OrderRecord>> ReadAllAsync(SqliteCommand command, CancellationToken ct)
    {
        var list = new List<OrderRecord>();
        await using var reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            list.Add(ReadOrder(reader));
        }

        return list;
    }

    private static OrderRecord ReadOrder(SqliteDataReader r) => new(
        Guid.ParseExact(r.GetString(0), "D"),
        r.GetString(1),
        Guid.ParseExact(r.GetString(2), "D"),
        r.GetString(3),
        Enum.Parse<OrderSide>(r.GetString(4), ignoreCase: false),
        decimal.Parse(r.GetString(5), CultureInfo.InvariantCulture),
        decimal.Parse(r.GetString(6), CultureInfo.InvariantCulture),
        r.IsDBNull(7) ? null : decimal.Parse(r.GetString(7), CultureInfo.InvariantCulture),
        decimal.Parse(r.GetString(8), CultureInfo.InvariantCulture),
        Enum.Parse<OrderStatus>(r.GetString(9), ignoreCase: false),
        r.IsDBNull(10) ? null : r.GetString(10),
        UtcTimestamp.ParseExplicitOffsetUtc(r.GetString(11)));
}

public sealed class SqlitePortfolioRepository : IPortfolioRepository
{
    private readonly SqliteConnectionFactory _connectionFactory;
    private readonly TimeProvider _timeProvider;

    public SqlitePortfolioRepository(SqliteConnectionFactory connectionFactory, TimeProvider? timeProvider = null)
    {
        ArgumentNullException.ThrowIfNull(connectionFactory);
        _connectionFactory = connectionFactory;
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    public async Task<PortfolioAccountRecord> GetOrCreateAccountAsync(string accountId, decimal initialCashUsd, CancellationToken ct = default)
    {
        await using var connection = await _connectionFactory.CreateOpenConnectionAsync(ct).ConfigureAwait(false);
        await using (var select = connection.CreateCommand())
        {
            select.CommandText = "SELECT account_id, cash_usd, peak_equity_usd, consecutive_exec_errors, updated_at FROM portfolio_accounts WHERE account_id = @id;";
            select.Parameters.AddWithValue("@id", accountId);
            await using var reader = await select.ExecuteReaderAsync(ct).ConfigureAwait(false);
            if (await reader.ReadAsync(ct).ConfigureAwait(false))
            {
                return new PortfolioAccountRecord(
                    reader.GetString(0),
                    decimal.Parse(reader.GetString(1), CultureInfo.InvariantCulture),
                    decimal.Parse(reader.GetString(2), CultureInfo.InvariantCulture),
                    reader.GetInt32(3),
                    UtcTimestamp.ParseExplicitOffsetUtc(reader.GetString(4)));
            }
        }

        var now = UtcTimestamp.NormalizeUtc(_timeProvider.GetUtcNow());
        var account = new PortfolioAccountRecord(accountId, initialCashUsd, initialCashUsd, 0, now);
        await using (var insert = connection.CreateCommand())
        {
            insert.CommandText = """
                INSERT INTO portfolio_accounts (account_id, cash_usd, peak_equity_usd, consecutive_exec_errors, updated_at)
                VALUES (@id, @cash, @peak, 0, @updated);
                """;
            insert.Parameters.AddWithValue("@id", account.AccountId);
            insert.Parameters.AddWithValue("@cash", account.CashUsd.ToString(CultureInfo.InvariantCulture));
            insert.Parameters.AddWithValue("@peak", account.PeakEquityUsd.ToString(CultureInfo.InvariantCulture));
            insert.Parameters.AddWithValue("@updated", UtcTimestamp.FormatCanonicalUtc(now));
            await insert.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }

        return account;
    }

    public async Task UpdateAccountAsync(PortfolioAccountRecord account, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(account);
        await using var connection = await _connectionFactory.CreateOpenConnectionAsync(ct).ConfigureAwait(false);
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = """
            UPDATE portfolio_accounts
            SET cash_usd = @cash, peak_equity_usd = @peak, consecutive_exec_errors = @errors, updated_at = @updated
            WHERE account_id = @id;
            """;
        cmd.Parameters.AddWithValue("@id", account.AccountId);
        cmd.Parameters.AddWithValue("@cash", account.CashUsd.ToString(CultureInfo.InvariantCulture));
        cmd.Parameters.AddWithValue("@peak", account.PeakEquityUsd.ToString(CultureInfo.InvariantCulture));
        cmd.Parameters.AddWithValue("@errors", account.ConsecutiveExecutionErrors);
        cmd.Parameters.AddWithValue("@updated", UtcTimestamp.FormatCanonicalUtc(account.UpdatedAtUtc));
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<PositionRecord>> GetPositionsAsync(CancellationToken ct = default)
    {
        await using var connection = await _connectionFactory.CreateOpenConnectionAsync(ct).ConfigureAwait(false);
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT symbol, quantity, average_price, stop_price, updated_at FROM positions ORDER BY symbol ASC;";
        var list = new List<PositionRecord>();
        await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            list.Add(new PositionRecord(
                reader.GetString(0),
                decimal.Parse(reader.GetString(1), CultureInfo.InvariantCulture),
                decimal.Parse(reader.GetString(2), CultureInfo.InvariantCulture),
                reader.IsDBNull(3) ? null : decimal.Parse(reader.GetString(3), CultureInfo.InvariantCulture),
                UtcTimestamp.ParseExplicitOffsetUtc(reader.GetString(4))));
        }

        return list;
    }

    public async Task UpsertPositionAsync(PositionRecord position, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(position);
        await using var connection = await _connectionFactory.CreateOpenConnectionAsync(ct).ConfigureAwait(false);
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = """
            INSERT INTO positions (symbol, quantity, average_price, stop_price, updated_at)
            VALUES (@symbol, @qty, @avg, @stop, @updated)
            ON CONFLICT(symbol) DO UPDATE SET
                quantity = excluded.quantity,
                average_price = excluded.average_price,
                stop_price = excluded.stop_price,
                updated_at = excluded.updated_at;
            """;
        cmd.Parameters.AddWithValue("@symbol", position.Symbol.Trim().ToUpperInvariant());
        cmd.Parameters.AddWithValue("@qty", position.Quantity.ToString(CultureInfo.InvariantCulture));
        cmd.Parameters.AddWithValue("@avg", position.AveragePrice.ToString(CultureInfo.InvariantCulture));
        cmd.Parameters.AddWithValue("@stop", position.StopPrice.HasValue ? position.StopPrice.Value.ToString(CultureInfo.InvariantCulture) : DBNull.Value);
        cmd.Parameters.AddWithValue("@updated", UtcTimestamp.FormatCanonicalUtc(position.UpdatedAtUtc));
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }
}

/// <summary>
/// Paper-trading-only simulated broker backed by SQLite <c>broker_positions</c>.
/// Contains ZERO real-money, exchange, or live broker integration.
/// </summary>
public sealed class SqliteSimulatedBroker : ISimulatedBroker
{
    private readonly SqliteConnectionFactory _connectionFactory;
    private readonly TimeProvider _timeProvider;

    public SqliteSimulatedBroker(SqliteConnectionFactory connectionFactory, TimeProvider? timeProvider = null)
    {
        ArgumentNullException.ThrowIfNull(connectionFactory);
        _connectionFactory = connectionFactory;
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    public async Task<IReadOnlyList<PositionRecord>> GetBrokerPositionsAsync(CancellationToken ct = default)
    {
        await using var connection = await _connectionFactory.CreateOpenConnectionAsync(ct).ConfigureAwait(false);
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT symbol, quantity, average_price, updated_at FROM broker_positions ORDER BY symbol ASC;";
        var list = new List<PositionRecord>();
        await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            list.Add(new PositionRecord(
                reader.GetString(0),
                decimal.Parse(reader.GetString(1), CultureInfo.InvariantCulture),
                decimal.Parse(reader.GetString(2), CultureInfo.InvariantCulture),
                StopPrice: null,
                UtcTimestamp.ParseExplicitOffsetUtc(reader.GetString(3))));
        }

        return list;
    }

    public async Task<SimulatedFillResult> SubmitSimulatedOrderAsync(
        string idempotencyKey,
        string symbol,
        OrderSide side,
        decimal quantity,
        decimal executionPrice,
        decimal costBpsPerSide,
        CancellationToken ct = default)
    {
        if (executionPrice <= 0m || quantity <= 0m)
        {
            return new SimulatedFillResult(false, null, 0m, "Invalid simulated order price or quantity.");
        }

        var normalizedSym = symbol.Trim().ToUpperInvariant();
        var feeUsd = Math.Round(quantity * executionPrice * (costBpsPerSide / 10_000m), 6, MidpointRounding.AwayFromZero);
        var nowUtc = UtcTimestamp.NormalizeUtc(_timeProvider.GetUtcNow());

        await using var connection = await _connectionFactory.CreateOpenConnectionAsync(ct).ConfigureAwait(false);
        await using var transaction = (SqliteTransaction)await connection.BeginTransactionAsync(ct).ConfigureAwait(false);

        decimal oldQty = 0m;
        decimal oldAvg = 0m;
        await using (var select = connection.CreateCommand())
        {
            select.Transaction = transaction;
            select.CommandText = "SELECT quantity, average_price FROM broker_positions WHERE symbol = @symbol;";
            select.Parameters.AddWithValue("@symbol", normalizedSym);
            await using var reader = await select.ExecuteReaderAsync(ct).ConfigureAwait(false);
            if (await reader.ReadAsync(ct).ConfigureAwait(false))
            {
                oldQty = decimal.Parse(reader.GetString(0), CultureInfo.InvariantCulture);
                oldAvg = decimal.Parse(reader.GetString(1), CultureInfo.InvariantCulture);
            }
        }

        decimal newQty;
        decimal newAvg;
        if (side == OrderSide.Buy)
        {
            newQty = oldQty + quantity;
            newAvg = ((oldQty * oldAvg) + (quantity * executionPrice)) / newQty;
        }
        else
        {
            if (quantity > oldQty)
            {
                return new SimulatedFillResult(false, null, 0m, $"Simulated short prohibited: requested sell {quantity} > held {oldQty} for {normalizedSym}.");
            }

            newQty = Math.Max(0m, oldQty - quantity);
            newAvg = newQty > 0m ? oldAvg : 0m;
        }

        await using (var upsert = connection.CreateCommand())
        {
            upsert.Transaction = transaction;
            upsert.CommandText = """
                INSERT INTO broker_positions (symbol, quantity, average_price, updated_at)
                VALUES (@symbol, @qty, @avg, @updated)
                ON CONFLICT(symbol) DO UPDATE SET
                    quantity = excluded.quantity,
                    average_price = excluded.average_price,
                    updated_at = excluded.updated_at;
                """;
            upsert.Parameters.AddWithValue("@symbol", normalizedSym);
            upsert.Parameters.AddWithValue("@qty", newQty.ToString(CultureInfo.InvariantCulture));
            upsert.Parameters.AddWithValue("@avg", newAvg.ToString(CultureInfo.InvariantCulture));
            upsert.Parameters.AddWithValue("@updated", UtcTimestamp.FormatCanonicalUtc(nowUtc));
            await upsert.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }

        await transaction.CommitAsync(ct).ConfigureAwait(false);
        return new SimulatedFillResult(true, executionPrice, feeUsd, null);
    }
}
