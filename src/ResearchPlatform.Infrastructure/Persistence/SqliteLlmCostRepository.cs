using System.Globalization;
using Microsoft.Data.Sqlite;
using ResearchPlatform.Application.Ports;
using ResearchPlatform.Domain.Common;

namespace ResearchPlatform.Infrastructure.Persistence;

public sealed class SqliteLlmCostRepository : ILlmCostRepository
{
    private readonly SqliteConnectionFactory _connectionFactory;

    public SqliteLlmCostRepository(SqliteConnectionFactory connectionFactory)
    {
        ArgumentNullException.ThrowIfNull(connectionFactory);
        _connectionFactory = connectionFactory;
    }

    public async Task AppendCostEntryAsync(LlmCostLedgerEntry entry, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(entry);
        await using var connection = await _connectionFactory.CreateOpenConnectionAsync(ct).ConfigureAwait(false);
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = """
            INSERT INTO llm_cost_ledger (
                entry_id, run_id, symbol, as_of, provider, model, prompt_version,
                status, cost_usd, is_stub, recorded_at
            )
            VALUES (
                @entry_id, @run_id, @symbol, @as_of, @provider, @model, @prompt_version,
                @status, @cost_usd, @is_stub, @recorded_at
            );
            """;
        cmd.Parameters.AddWithValue("@entry_id", entry.EntryId.ToString("D"));
        cmd.Parameters.AddWithValue("@run_id", entry.RunId.HasValue ? entry.RunId.Value.ToString("D") : DBNull.Value);
        cmd.Parameters.AddWithValue("@symbol", entry.Symbol.Trim().ToUpperInvariant());
        cmd.Parameters.AddWithValue("@as_of", UtcTimestamp.FormatCanonicalUtc(entry.AsOfUtc));
        cmd.Parameters.AddWithValue("@provider", entry.Provider);
        cmd.Parameters.AddWithValue("@model", entry.Model);
        cmd.Parameters.AddWithValue("@prompt_version", entry.PromptVersion);
        cmd.Parameters.AddWithValue("@status", entry.Status);
        cmd.Parameters.AddWithValue("@cost_usd", entry.CostUsd.ToString(CultureInfo.InvariantCulture));
        cmd.Parameters.AddWithValue("@is_stub", entry.IsStub ? 1L : 0L);
        cmd.Parameters.AddWithValue("@recorded_at", UtcTimestamp.FormatCanonicalUtc(entry.RecordedAtUtc));
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    public async Task<decimal> GetUtcDaySpendAsync(DateOnly utcDate, CancellationToken ct = default)
    {
        var start = new DateTimeOffset(utcDate.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);
        var end = start.AddDays(1);
        return await SumSpendInRangeAsync(start, end, ct).ConfigureAwait(false);
    }

    public async Task<decimal> GetUtcMonthSpendAsync(int year, int month, CancellationToken ct = default)
    {
        var start = new DateTimeOffset(year, month, 1, 0, 0, 0, TimeSpan.Zero);
        var end = start.AddMonths(1);
        return await SumSpendInRangeAsync(start, end, ct).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<LlmCostLedgerEntry>> GetRecentEntriesAsync(int limit = 50, CancellationToken ct = default)
    {
        var clamped = Math.Clamp(limit, 1, 500);
        await using var connection = await _connectionFactory.CreateOpenConnectionAsync(ct).ConfigureAwait(false);
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = """
            SELECT entry_id, run_id, symbol, as_of, provider, model, prompt_version,
                   status, cost_usd, is_stub, recorded_at
            FROM llm_cost_ledger
            ORDER BY recorded_at DESC
            LIMIT @limit;
            """;
        cmd.Parameters.AddWithValue("@limit", clamped);

        var list = new List<LlmCostLedgerEntry>();
        await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            list.Add(new LlmCostLedgerEntry(
                Guid.ParseExact(reader.GetString(0), "D"),
                reader.IsDBNull(1) ? null : Guid.ParseExact(reader.GetString(1), "D"),
                reader.GetString(2),
                UtcTimestamp.ParseExplicitOffsetUtc(reader.GetString(3)),
                reader.GetString(4),
                reader.GetString(5),
                reader.GetString(6),
                reader.GetString(7),
                decimal.Parse(reader.GetString(8), CultureInfo.InvariantCulture),
                reader.GetInt64(9) != 0L,
                UtcTimestamp.ParseExplicitOffsetUtc(reader.GetString(10))));
        }

        return list;
    }

    private async Task<decimal> SumSpendInRangeAsync(DateTimeOffset startInclusive, DateTimeOffset endExclusive, CancellationToken ct)
    {
        await using var connection = await _connectionFactory.CreateOpenConnectionAsync(ct).ConfigureAwait(false);
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = """
            SELECT cost_usd FROM llm_cost_ledger
            WHERE recorded_at >= @start AND recorded_at < @end;
            """;
        cmd.Parameters.AddWithValue("@start", UtcTimestamp.FormatCanonicalUtc(startInclusive));
        cmd.Parameters.AddWithValue("@end", UtcTimestamp.FormatCanonicalUtc(endExclusive));

        var sum = 0m;
        await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            sum += decimal.Parse(reader.GetString(0), CultureInfo.InvariantCulture);
        }

        return sum;
    }
}
