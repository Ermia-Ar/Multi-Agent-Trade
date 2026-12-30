using System.Globalization;
using System.Text;
using Microsoft.Data.Sqlite;
using ResearchPlatform.Application.Ports;
using ResearchPlatform.Domain.Common;
using ResearchPlatform.Domain.Entities;

namespace ResearchPlatform.Infrastructure.Persistence;

/// <summary>
/// Append-only SQLite repository for decision runs and signals.
/// Exposes only insert and read operations (no updates or deletes).
/// </summary>
public sealed class SqliteDecisionLogRepository : IDecisionLogRepository
{
    private readonly SqliteConnectionFactory _connectionFactory;

    public SqliteDecisionLogRepository(SqliteConnectionFactory connectionFactory)
    {
        ArgumentNullException.ThrowIfNull(connectionFactory);
        _connectionFactory = connectionFactory;
    }

    public async Task AppendDecisionRunAsync(DecisionRun run, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(run);

        await using var connection = await _connectionFactory.CreateOpenConnectionAsync(ct).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO decision_runs (
                run_id, as_of, code_version, config_version, portfolio_snapshot_json,
                input_snapshot_hash, input_snapshot_manifest_json, created_at
            )
            VALUES (
                @run_id, @as_of, @code_version, @config_version, @portfolio_snapshot_json,
                @input_snapshot_hash, @input_snapshot_manifest_json, @created_at
            );
            """;
        command.Parameters.AddWithValue("@run_id", run.RunId.ToString("D"));
        command.Parameters.AddWithValue("@as_of", UtcTimestamp.FormatCanonicalUtc(run.AsOfUtc));
        command.Parameters.AddWithValue("@code_version", run.CodeVersion);
        command.Parameters.AddWithValue("@config_version", run.ConfigVersion);
        command.Parameters.AddWithValue("@portfolio_snapshot_json", run.PortfolioSnapshotJson);
        command.Parameters.AddWithValue("@input_snapshot_hash", run.InputSnapshotHash);
        command.Parameters.AddWithValue("@input_snapshot_manifest_json", run.InputSnapshotManifestJson);
        command.Parameters.AddWithValue("@created_at", UtcTimestamp.FormatCanonicalUtc(run.CreatedAtUtc));

        await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    public async Task AppendSignalAsync(SignalRecord signal, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(signal);

        await using var connection = await _connectionFactory.CreateOpenConnectionAsync(ct).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO signals (
                signal_id, run_id, type, payload_json, raw_output, version, cost_usd, created_at
            )
            VALUES (
                @signal_id, @run_id, @type, @payload_json, @raw_output, @version, @cost_usd, @created_at
            );
            """;
        command.Parameters.AddWithValue("@signal_id", signal.SignalId.ToString("D"));
        command.Parameters.AddWithValue("@run_id", signal.RunId.ToString("D"));
        command.Parameters.AddWithValue("@type", signal.Type.ToString());
        command.Parameters.AddWithValue("@payload_json", signal.PayloadJson);
        command.Parameters.AddWithValue("@raw_output", (object?)signal.RawOutput ?? DBNull.Value);
        command.Parameters.AddWithValue("@version", signal.Version);
        command.Parameters.AddWithValue("@cost_usd", signal.CostUsd.ToString(CultureInfo.InvariantCulture));
        command.Parameters.AddWithValue("@created_at", UtcTimestamp.FormatCanonicalUtc(signal.CreatedAtUtc));

        await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    public async Task<DecisionRun?> GetDecisionRunAsync(Guid runId, CancellationToken ct = default)
    {
        await using var connection = await _connectionFactory.CreateOpenConnectionAsync(ct).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT run_id, as_of, code_version, config_version, portfolio_snapshot_json,
                   input_snapshot_hash, input_snapshot_manifest_json, created_at
            FROM decision_runs
            WHERE run_id = @run_id;
            """;
        command.Parameters.AddWithValue("@run_id", runId.ToString("D"));

        await using var reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        if (!await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            return null;
        }

        return ReadDecisionRun(reader);
    }

    public async Task<IReadOnlyList<DecisionRun>> GetDecisionRunsAsOfRangeAsync(
        DateTimeOffset? fromUtc = null,
        DateTimeOffset? toUtc = null,
        CancellationToken ct = default)
    {
        await using var connection = await _connectionFactory.CreateOpenConnectionAsync(ct).ConfigureAwait(false);
        await using var command = connection.CreateCommand();

        var sql = new StringBuilder("""
            SELECT run_id, as_of, code_version, config_version, portfolio_snapshot_json,
                   input_snapshot_hash, input_snapshot_manifest_json, created_at
            FROM decision_runs
            WHERE 1 = 1
            """);

        if (fromUtc.HasValue)
        {
            sql.AppendLine();
            sql.Append("  AND as_of >= @from_utc");
            command.Parameters.AddWithValue("@from_utc", UtcTimestamp.FormatCanonicalUtc(fromUtc.Value));
        }

        if (toUtc.HasValue)
        {
            sql.AppendLine();
            sql.Append("  AND as_of <= @to_utc");
            command.Parameters.AddWithValue("@to_utc", UtcTimestamp.FormatCanonicalUtc(toUtc.Value));
        }

        sql.AppendLine();
        sql.Append("ORDER BY as_of ASC, created_at ASC, run_id ASC;");
        command.CommandText = sql.ToString();

        var runs = new List<DecisionRun>();
        await using var reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            runs.Add(ReadDecisionRun(reader));
        }

        return runs;
    }

    public async Task<IReadOnlyList<SignalRecord>> GetSignalsForRunAsync(Guid runId, CancellationToken ct = default)
    {
        await using var connection = await _connectionFactory.CreateOpenConnectionAsync(ct).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT signal_id, run_id, type, payload_json, raw_output, version, cost_usd, created_at
            FROM signals
            WHERE run_id = @run_id
            ORDER BY created_at ASC, signal_id ASC;
            """;
        command.Parameters.AddWithValue("@run_id", runId.ToString("D"));

        var signals = new List<SignalRecord>();
        await using var reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            signals.Add(ReadSignalRecord(reader));
        }

        return signals;
    }

    private static DecisionRun ReadDecisionRun(SqliteDataReader reader)
    {
        var runId = Guid.ParseExact(reader.GetString(0), "D");
        var asOfUtc = UtcTimestamp.ParseExplicitOffsetUtc(reader.GetString(1));
        var codeVersion = reader.GetString(2);
        var configVersion = reader.GetString(3);
        var portfolioSnapshotJson = reader.GetString(4);
        var inputSnapshotHash = reader.GetString(5);
        var inputSnapshotManifest = SnapshotManifest.FromJson(reader.GetString(6));
        var createdAtUtc = UtcTimestamp.ParseExplicitOffsetUtc(reader.GetString(7));

        return new DecisionRun(
            runId,
            asOfUtc,
            codeVersion,
            configVersion,
            portfolioSnapshotJson,
            inputSnapshotHash,
            inputSnapshotManifest,
            createdAtUtc);
    }

    private static SignalRecord ReadSignalRecord(SqliteDataReader reader)
    {
        var signalId = Guid.ParseExact(reader.GetString(0), "D");
        var runId = Guid.ParseExact(reader.GetString(1), "D");
        var rawType = reader.GetString(2);
        if (!Enum.TryParse<SignalType>(rawType, ignoreCase: false, out var type) || !Enum.IsDefined(type))
        {
            throw new InvalidOperationException($"Unknown SignalType '{rawType}' for signal '{signalId:D}'.");
        }

        var payloadJson = reader.GetString(3);
        var rawOutput = reader.IsDBNull(4) ? null : reader.GetString(4);
        var version = reader.GetString(5);
        var costUsd = decimal.Parse(reader.GetString(6), CultureInfo.InvariantCulture);
        var createdAtUtc = UtcTimestamp.ParseExplicitOffsetUtc(reader.GetString(7));

        return new SignalRecord(signalId, runId, type, payloadJson, rawOutput, version, costUsd, createdAtUtc);
    }
}
