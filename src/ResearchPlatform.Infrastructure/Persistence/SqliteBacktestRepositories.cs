using System.Globalization;
using Microsoft.Data.Sqlite;
using ResearchPlatform.Application.Ports;
using ResearchPlatform.Domain.Common;
using ResearchPlatform.Domain.Entities;

namespace ResearchPlatform.Infrastructure.Persistence;

/// <summary>
/// Append-only SQLite repository for isolated offline forward-return outcomes.
/// </summary>
public sealed class SqliteOutcomeRepository : IOutcomeRepository
{
    private const string DateFormat = "yyyy-MM-dd";
    private readonly SqliteConnectionFactory _connectionFactory;

    public SqliteOutcomeRepository(SqliteConnectionFactory connectionFactory)
    {
        ArgumentNullException.ThrowIfNull(connectionFactory);
        _connectionFactory = connectionFactory;
    }

    public async Task AppendOutcomesAsync(IReadOnlyList<OutcomeRecord> outcomes, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(outcomes);
        if (outcomes.Count == 0)
        {
            return;
        }

        await using var connection = await _connectionFactory.CreateOpenConnectionAsync(ct).ConfigureAwait(false);
        await using var transaction = (SqliteTransaction)await connection.BeginTransactionAsync(ct).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            INSERT INTO outcomes (
                outcome_id, run_id, symbol, as_of, reference_date,
                return_1d, return_5d, return_20d, was_rejected, created_at
            )
            VALUES (
                @outcome_id, @run_id, @symbol, @as_of, @reference_date,
                @return_1d, @return_5d, @return_20d, @was_rejected, @created_at
            );
            """;

        var pId = command.Parameters.Add("@outcome_id", SqliteType.Text);
        var pRun = command.Parameters.Add("@run_id", SqliteType.Text);
        var pSym = command.Parameters.Add("@symbol", SqliteType.Text);
        var pAsOf = command.Parameters.Add("@as_of", SqliteType.Text);
        var pRefDate = command.Parameters.Add("@reference_date", SqliteType.Text);
        var pR1 = command.Parameters.Add("@return_1d", SqliteType.Text);
        var pR5 = command.Parameters.Add("@return_5d", SqliteType.Text);
        var pR20 = command.Parameters.Add("@return_20d", SqliteType.Text);
        var pRej = command.Parameters.Add("@was_rejected", SqliteType.Integer);
        var pCreated = command.Parameters.Add("@created_at", SqliteType.Text);

        foreach (var o in outcomes)
        {
            pId.Value = o.OutcomeId.ToString("D");
            pRun.Value = o.RunId.ToString("D");
            pSym.Value = o.Symbol;
            pAsOf.Value = UtcTimestamp.FormatCanonicalUtc(o.AsOfUtc);
            pRefDate.Value = o.ReferenceDate.ToString(DateFormat, CultureInfo.InvariantCulture);
            pR1.Value = o.Return1d.HasValue ? o.Return1d.Value.ToString(CultureInfo.InvariantCulture) : DBNull.Value;
            pR5.Value = o.Return5d.HasValue ? o.Return5d.Value.ToString(CultureInfo.InvariantCulture) : DBNull.Value;
            pR20.Value = o.Return20d.HasValue ? o.Return20d.Value.ToString(CultureInfo.InvariantCulture) : DBNull.Value;
            pRej.Value = o.WasRejected ? 1L : 0L;
            pCreated.Value = UtcTimestamp.FormatCanonicalUtc(o.CreatedAtUtc);
            await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }

        await transaction.CommitAsync(ct).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<OutcomeRecord>> GetOutcomesForRunAsync(Guid runId, CancellationToken ct = default)
    {
        await using var connection = await _connectionFactory.CreateOpenConnectionAsync(ct).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT outcome_id, run_id, symbol, as_of, reference_date,
                   return_1d, return_5d, return_20d, was_rejected, created_at
            FROM outcomes
            WHERE run_id = @run_id
            ORDER BY symbol ASC, reference_date ASC;
            """;
        command.Parameters.AddWithValue("@run_id", runId.ToString("D"));
        return await ReadOutcomesAsync(command, ct).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<OutcomeRecord>> GetAllOutcomesAsync(CancellationToken ct = default)
    {
        await using var connection = await _connectionFactory.CreateOpenConnectionAsync(ct).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT outcome_id, run_id, symbol, as_of, reference_date,
                   return_1d, return_5d, return_20d, was_rejected, created_at
            FROM outcomes
            ORDER BY as_of ASC, symbol ASC;
            """;
        return await ReadOutcomesAsync(command, ct).ConfigureAwait(false);
    }

    private static async Task<IReadOnlyList<OutcomeRecord>> ReadOutcomesAsync(SqliteCommand command, CancellationToken ct)
    {
        var results = new List<OutcomeRecord>();
        await using var reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            results.Add(new OutcomeRecord(
                Guid.ParseExact(reader.GetString(0), "D"),
                Guid.ParseExact(reader.GetString(1), "D"),
                reader.GetString(2),
                UtcTimestamp.ParseExplicitOffsetUtc(reader.GetString(3)),
                DateOnly.ParseExact(reader.GetString(4), DateFormat, CultureInfo.InvariantCulture),
                reader.IsDBNull(5) ? null : decimal.Parse(reader.GetString(5), CultureInfo.InvariantCulture),
                reader.IsDBNull(6) ? null : decimal.Parse(reader.GetString(6), CultureInfo.InvariantCulture),
                reader.IsDBNull(7) ? null : decimal.Parse(reader.GetString(7), CultureInfo.InvariantCulture),
                reader.GetInt64(8) != 0L,
                UtcTimestamp.ParseExplicitOffsetUtc(reader.GetString(9))));
        }

        return results;
    }
}

/// <summary>
/// Append-only SQLite repository for experiment backtest summary records.
/// </summary>
public sealed class SqliteExperimentRepository : IExperimentRepository
{
    private const string DateFormat = "yyyy-MM-dd";
    private readonly SqliteConnectionFactory _connectionFactory;

    public SqliteExperimentRepository(SqliteConnectionFactory connectionFactory)
    {
        ArgumentNullException.ThrowIfNull(connectionFactory);
        _connectionFactory = connectionFactory;
    }

    public async Task AppendExperimentRunAsync(ExperimentRunRecord record, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(record);

        await using var connection = await _connectionFactory.CreateOpenConnectionAsync(ct).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO experiment_runs (
                experiment_id, arm, strategy_version, from_date, to_date, cost_bps,
                net_return, sharpe_ratio, max_drawdown, turnover,
                trading_cost_usd, llm_cost_usd, metrics_json, is_synthetic_data, created_at
            )
            VALUES (
                @experiment_id, @arm, @strategy_version, @from_date, @to_date, @cost_bps,
                @net_return, @sharpe_ratio, @max_drawdown, @turnover,
                @trading_cost_usd, @llm_cost_usd, @metrics_json, @is_synthetic_data, @created_at
            );
            """;

        command.Parameters.AddWithValue("@experiment_id", record.ExperimentId.ToString("D"));
        command.Parameters.AddWithValue("@arm", TradingUniverse.ToArmCode(record.Arm));
        command.Parameters.AddWithValue("@strategy_version", record.StrategyVersion);
        command.Parameters.AddWithValue("@from_date", record.FromDate.ToString(DateFormat, CultureInfo.InvariantCulture));
        command.Parameters.AddWithValue("@to_date", record.ToDate.ToString(DateFormat, CultureInfo.InvariantCulture));
        command.Parameters.AddWithValue("@cost_bps", record.CostBps.ToString(CultureInfo.InvariantCulture));
        command.Parameters.AddWithValue("@net_return", record.NetReturn.ToString(CultureInfo.InvariantCulture));
        command.Parameters.AddWithValue("@sharpe_ratio", record.SharpeRatio.ToString(CultureInfo.InvariantCulture));
        command.Parameters.AddWithValue("@max_drawdown", record.MaxDrawdown.ToString(CultureInfo.InvariantCulture));
        command.Parameters.AddWithValue("@turnover", record.Turnover.ToString(CultureInfo.InvariantCulture));
        command.Parameters.AddWithValue("@trading_cost_usd", record.TradingCostUsd.ToString(CultureInfo.InvariantCulture));
        command.Parameters.AddWithValue("@llm_cost_usd", record.LlmCostUsd.ToString(CultureInfo.InvariantCulture));
        command.Parameters.AddWithValue("@metrics_json", record.MetricsJson);
        command.Parameters.AddWithValue("@is_synthetic_data", record.IsSyntheticData ? 1L : 0L);
        command.Parameters.AddWithValue("@created_at", UtcTimestamp.FormatCanonicalUtc(record.CreatedAtUtc));

        await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<ExperimentRunRecord>> GetExperimentRunsAsync(
        ExperimentArm? arm = null,
        CancellationToken ct = default)
    {
        await using var connection = await _connectionFactory.CreateOpenConnectionAsync(ct).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = arm.HasValue
            ? """
              SELECT experiment_id, arm, strategy_version, from_date, to_date, cost_bps,
                     net_return, sharpe_ratio, max_drawdown, turnover,
                     trading_cost_usd, llm_cost_usd, metrics_json, is_synthetic_data, created_at
              FROM experiment_runs
              WHERE arm = @arm
              ORDER BY created_at DESC;
              """
            : """
              SELECT experiment_id, arm, strategy_version, from_date, to_date, cost_bps,
                     net_return, sharpe_ratio, max_drawdown, turnover,
                     trading_cost_usd, llm_cost_usd, metrics_json, is_synthetic_data, created_at
              FROM experiment_runs
              ORDER BY created_at DESC;
              """;

        if (arm.HasValue)
        {
            command.Parameters.AddWithValue("@arm", TradingUniverse.ToArmCode(arm.Value));
        }

        var results = new List<ExperimentRunRecord>();
        await using var reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            results.Add(new ExperimentRunRecord(
                Guid.ParseExact(reader.GetString(0), "D"),
                TradingUniverse.ParseArmCode(reader.GetString(1)),
                reader.GetString(2),
                DateOnly.ParseExact(reader.GetString(3), DateFormat, CultureInfo.InvariantCulture),
                DateOnly.ParseExact(reader.GetString(4), DateFormat, CultureInfo.InvariantCulture),
                decimal.Parse(reader.GetString(5), CultureInfo.InvariantCulture),
                decimal.Parse(reader.GetString(6), CultureInfo.InvariantCulture),
                decimal.Parse(reader.GetString(7), CultureInfo.InvariantCulture),
                decimal.Parse(reader.GetString(8), CultureInfo.InvariantCulture),
                decimal.Parse(reader.GetString(9), CultureInfo.InvariantCulture),
                decimal.Parse(reader.GetString(10), CultureInfo.InvariantCulture),
                decimal.Parse(reader.GetString(11), CultureInfo.InvariantCulture),
                reader.GetString(12),
                reader.GetInt64(13) != 0L,
                UtcTimestamp.ParseExplicitOffsetUtc(reader.GetString(14))));
        }

        return results;
    }
}
