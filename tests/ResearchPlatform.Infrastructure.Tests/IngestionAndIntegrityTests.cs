using Microsoft.Data.Sqlite;
using ResearchPlatform.Domain.Entities;
using ResearchPlatform.Domain.Exceptions;

namespace ResearchPlatform.Infrastructure.Tests;

public sealed class IngestionAndIntegrityTests
{
    private static readonly DateTimeOffset T1 = new(2026, 1, 6, 22, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task MarketBars_IdempotencyConflictAndRollbackWorkTransactionally()
    {
        using var db = new TempSqliteDatabase();
        await db.InitializeAsync();

        var bar1 = new MarketBar("SPY", new DateOnly(2026, 1, 6), 580m, 585m, 579m, 584m, 1000, 584m, T1, "src");
        var bar1Dup = new MarketBar("spy", new DateOnly(2026, 1, 6), 580m, 585m, 579m, 584m, 1000, 584m, T1.ToOffset(TimeSpan.FromHours(-5)), "src");

        // In-batch identical duplicate is skipped.
        var first = await db.DataRepository.IngestMarketBarsAsync([bar1, bar1Dup]);
        Assert.Equal(new IngestionResult(1, 1), first);

        // Re-ingesting identical row is skipped.
        var second = await db.DataRepository.IngestMarketBarsAsync([bar1]);
        Assert.Equal(new IngestionResult(0, 1), second);

        // Batch containing valid new row + conflicting row rolls back entire transaction.
        var validNew = new MarketBar("TLT", new DateOnly(2026, 1, 6), 88m, 89m, 87m, 88.5m, 500, 88.5m, T1, "src");
        var conflicting = new MarketBar("SPY", new DateOnly(2026, 1, 6), 580m, 585m, 579m, 583m, 1000, 583m, T1, "src");
        await Assert.ThrowsAsync<IngestionConflictException>(() =>
            db.DataRepository.IngestMarketBarsAsync([validNew, conflicting]));

        var afterRollback = await db.DataRepository.GetMarketBarsAsOfAsync(T1);
        Assert.Single(afterRollback);
        Assert.Equal("SPY", afterRollback[0].Symbol);
        Assert.Equal(584m, afterRollback[0].Close);

        // In-batch conflicting rows roll back too.
        var inBatchA = new MarketBar("GLD", new DateOnly(2026, 1, 6), 240m, 242m, 239m, 241m, 100, 241m, T1, "src");
        var inBatchB = new MarketBar("GLD", new DateOnly(2026, 1, 6), 240m, 242m, 239m, 241.5m, 100, 241.5m, T1, "src");
        await Assert.ThrowsAsync<IngestionConflictException>(() =>
            db.DataRepository.IngestMarketBarsAsync([inBatchA, inBatchB]));

        var afterInBatchRollback = await db.DataRepository.GetMarketBarsAsOfAsync(T1);
        Assert.Single(afterInBatchRollback);
    }

    [Fact]
    public async Task NewsItems_IdempotencyConflictAndRollbackWorkTransactionally()
    {
        using var db = new TempSqliteDatabase();
        await db.InitializeAsync();

        var n1 = new NewsItem("n-1", T1.AddMinutes(-5), T1, "wire", ["SPY", "TLT"], "Headline", "Body");
        var n1Dup = new NewsItem("n-1", T1.AddMinutes(-5).ToOffset(TimeSpan.FromHours(-5)), T1.ToOffset(TimeSpan.FromHours(-5)), "wire", ["tlt", "spy"], "Headline", "Body");

        var first = await db.DataRepository.IngestNewsItemsAsync([n1, n1Dup]);
        Assert.Equal(new IngestionResult(1, 1), first);

        var second = await db.DataRepository.IngestNewsItemsAsync([n1]);
        Assert.Equal(new IngestionResult(0, 1), second);

        // Valid new item + conflicting existing key rolls back entire transaction.
        var validNew = new NewsItem("n-2", T1.AddMinutes(-5), T1, "wire", ["GLD"], "New", "New body");
        var conflicting = new NewsItem("n-1", T1.AddMinutes(-5), T1, "wire", ["SPY", "TLT"], "Tampered", "Different body");
        await Assert.ThrowsAsync<IngestionConflictException>(() =>
            db.DataRepository.IngestNewsItemsAsync([validNew, conflicting]));

        var afterRollback = await db.DataRepository.GetNewsItemsAsOfAsync(T1);
        Assert.Single(afterRollback);
        Assert.Equal("n-1", afterRollback[0].Id);
        Assert.Equal("Headline", afterRollback[0].Title);

        // In-batch conflict rolls back too.
        var inBatchA = new NewsItem("n-3", T1.AddMinutes(-5), T1, "wire", ["EFA"], "A", "Body A");
        var inBatchB = new NewsItem("n-3", T1.AddMinutes(-5), T1, "wire", ["EFA"], "B", "Body B");
        await Assert.ThrowsAsync<IngestionConflictException>(() =>
            db.DataRepository.IngestNewsItemsAsync([inBatchA, inBatchB]));

        var afterInBatchRollback = await db.DataRepository.GetNewsItemsAsOfAsync(T1);
        Assert.Single(afterInBatchRollback);
    }

    [Fact]
    public async Task AppendOnlyTriggers_BlockUpdateAndDeleteOnAllFourDomainTables()
    {
        using var db = new TempSqliteDatabase();
        await db.InitializeAsync();

        var bar = new MarketBar("SPY", new DateOnly(2026, 1, 6), 580m, 585m, 579m, 584m, 1000, 584m, T1, "src");
        var news = new NewsItem("n-1", T1.AddMinutes(-5), T1, "wire", ["SPY"], "Title", "Body");
        await db.DataRepository.IngestMarketBarsAsync([bar]);
        await db.DataRepository.IngestNewsItemsAsync([news]);
        var (run, _) = await db.DecisionLogService.StartDecisionRunAsync(T1, "v1", "cfg", "{}");
        var signal = new SignalRecord(Guid.NewGuid(), run.RunId, SignalType.Quant, "{}", null, "s1", 0m, T1);
        await db.DecisionLogService.RecordSignalAsync(signal);

        var statements = new[]
        {
            "UPDATE market_bars SET close = '999';",
            "DELETE FROM market_bars;",
            "UPDATE news_items SET title = 'changed';",
            "DELETE FROM news_items;",
            "UPDATE decision_runs SET code_version = 'changed';",
            "DELETE FROM decision_runs;",
            "UPDATE signals SET version = 'changed';",
            "DELETE FROM signals;"
        };

        await using var connection = await db.ConnectionFactory.CreateOpenConnectionAsync();
        foreach (var sql in statements)
        {
            await using var cmd = connection.CreateCommand();
            cmd.CommandText = sql;
            var ex = await Assert.ThrowsAsync<SqliteException>(() => cmd.ExecuteNonQueryAsync());
            Assert.Contains("append-only", ex.Message, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public async Task SchemaMigration_Version2_CreatesOnlyLockedM0TablesAndTenTriggers()
    {
        using var db = new TempSqliteDatabase();
        await db.Migrator.MigrateToVersionAsync(2);
        await db.Migrator.MigrateToVersionAsync(2); // Idempotent.

        await using var connection = await db.ConnectionFactory.CreateOpenConnectionAsync();

        var tables = new List<string>();
        await using (var cmd = connection.CreateCommand())
        {
            cmd.CommandText = "SELECT name FROM sqlite_master WHERE type='table' AND name NOT LIKE 'sqlite_%' ORDER BY name;";
            await using var reader = await cmd.ExecuteReaderAsync();
            while (await reader.ReadAsync())
            {
                tables.Add(reader.GetString(0));
            }
        }

        Assert.Equal(
            ["decision_runs", "market_bars", "news_items", "schema_migrations", "signals"],
            tables);

        var triggers = new List<string>();
        await using (var cmd = connection.CreateCommand())
        {
            cmd.CommandText = "SELECT name FROM sqlite_master WHERE type='trigger' ORDER BY name;";
            await using var reader = await cmd.ExecuteReaderAsync();
            while (await reader.ReadAsync())
            {
                triggers.Add(reader.GetString(0));
            }
        }

        Assert.Equal(10, triggers.Count);
        Assert.Equal(
            [
                "trg_decision_runs_no_delete",
                "trg_decision_runs_no_update",
                "trg_market_bars_no_delete",
                "trg_market_bars_no_update",
                "trg_news_items_no_delete",
                "trg_news_items_no_update",
                "trg_schema_migrations_no_delete",
                "trg_schema_migrations_no_update",
                "trg_signals_no_delete",
                "trg_signals_no_update"
            ],
            triggers);

        var migrations = new List<(long Version, string Name)>();
        await using (var cmd = connection.CreateCommand())
        {
            cmd.CommandText = "SELECT version, name FROM schema_migrations ORDER BY version ASC;";
            await using var reader = await cmd.ExecuteReaderAsync();
            while (await reader.ReadAsync())
            {
                migrations.Add((reader.GetInt64(0), reader.GetString(1)));
            }
        }

        Assert.Equal(
            [
                (1L, "001_M0_Initial"),
                (2L, "002_M0_SnapshotManifestAndIngestedAt")
            ],
            migrations);
    }

    [Fact]
    public async Task SchemaMigration_UpgradesExistingVersion1DatabaseToVersion2Cleanly()
    {
        using var db = new TempSqliteDatabase();
        await db.Migrator.MigrateToVersionAsync(1);

        var runId = Guid.NewGuid();
        var signalId = Guid.NewGuid();
        var fakeHash = new string('a', 64);

        await using (var connection = await db.ConnectionFactory.CreateOpenConnectionAsync())
        {
            await using var seed = connection.CreateCommand();
            seed.CommandText = $$"""
                INSERT INTO market_bars (symbol, date, open, high, low, close, volume, adjusted_close, available_at, source)
                VALUES ('SPY', '2026-01-05', '580', '585', '579', '584', 1000, '584', '2026-01-05T22:00:00.0000000Z', 'legacy');

                INSERT INTO news_items (id, published_at, available_at, source, symbols_json, title, content, url, content_hash)
                VALUES ('n-legacy', '2026-01-05T21:00:00.0000000Z', '2026-01-05T21:05:00.0000000Z', 'wire', '["SPY"]', 'Legacy', 'Body', NULL, '{{fakeHash}}');

                INSERT INTO decision_runs (run_id, as_of, code_version, config_version, portfolio_snapshot_json, input_snapshot_hash, created_at)
                VALUES ('{{runId:D}}', '2026-01-05T22:00:00.0000000Z', 'v0', 'c0', '{}', '{{fakeHash}}', '2026-01-05T22:01:00.0000000Z');

                INSERT INTO signals (signal_id, run_id, type, payload_json, raw_output, version, cost_usd, created_at)
                VALUES ('{{signalId:D}}', '{{runId:D}}', 'Quant', '{}', NULL, 's0', '0', '2026-01-05T22:02:00.0000000Z');
                """;
            await seed.ExecuteNonQueryAsync();
        }

        // Upgrade to v2 and verify idempotency.
        await db.Migrator.MigrateToVersionAsync(2);
        await db.Migrator.MigrateToVersionAsync(2);

        await using (var connection = await db.ConnectionFactory.CreateOpenConnectionAsync())
        {
            await using var countCmd = connection.CreateCommand();
            countCmd.CommandText = "SELECT COUNT(1) FROM schema_migrations;";
            Assert.Equal(2L, Convert.ToInt64(await countCmd.ExecuteScalarAsync()));

            await using var barCmd = connection.CreateCommand();
            barCmd.CommandText = "SELECT close, ingested_at FROM market_bars WHERE symbol = 'SPY';";
            await using (var reader = await barCmd.ExecuteReaderAsync())
            {
                Assert.True(await reader.ReadAsync());
                Assert.Equal("584", reader.GetString(0));
                Assert.Equal("1970-01-01T00:00:00.0000000Z", reader.GetString(1));
            }

            await using var runCmd = connection.CreateCommand();
            runCmd.CommandText = "SELECT input_snapshot_manifest_json FROM decision_runs WHERE run_id = @run_id;";
            runCmd.Parameters.AddWithValue("@run_id", runId.ToString("D"));
            Assert.Equal("{\"market_bars\":[],\"news_items\":[]}", (string?)await runCmd.ExecuteScalarAsync());
        }
    }

    [Fact]
    public async Task ConnectionFactory_EnablesForeignKeysAndRecursiveTriggersOnEveryConnection()
    {
        using var db = new TempSqliteDatabase();
        await db.InitializeAsync();

        using (var syncConn = db.ConnectionFactory.CreateOpenConnection())
        {
            using var fkCmd = syncConn.CreateCommand();
            fkCmd.CommandText = "PRAGMA foreign_keys;";
            Assert.Equal(1L, Convert.ToInt64(fkCmd.ExecuteScalar()));

            using var rtCmd = syncConn.CreateCommand();
            rtCmd.CommandText = "PRAGMA recursive_triggers;";
            Assert.Equal(1L, Convert.ToInt64(rtCmd.ExecuteScalar()));
        }

        await using (var asyncConn = await db.ConnectionFactory.CreateOpenConnectionAsync())
        {
            await using var fkCmd = asyncConn.CreateCommand();
            fkCmd.CommandText = "PRAGMA foreign_keys;";
            Assert.Equal(1L, Convert.ToInt64(await fkCmd.ExecuteScalarAsync()));

            await using var rtCmd = asyncConn.CreateCommand();
            rtCmd.CommandText = "PRAGMA recursive_triggers;";
            Assert.Equal(1L, Convert.ToInt64(await rtCmd.ExecuteScalarAsync()));
        }
    }

    [Fact]
    public async Task InsertOrReplace_CannotOverwriteRowInAnyTable()
    {
        using var db = new TempSqliteDatabase();
        await db.InitializeAsync();

        var bar = new MarketBar("SPY", new DateOnly(2026, 1, 6), 580m, 585m, 579m, 584m, 1000, 584m, T1, "src");
        var news = new NewsItem("n-1", T1.AddMinutes(-5), T1, "wire", ["SPY"], "Original", "Original body");
        await db.DataRepository.IngestMarketBarsAsync([bar]);
        await db.DataRepository.IngestNewsItemsAsync([news]);
        var (run, _) = await db.DecisionLogService.StartDecisionRunAsync(T1, "v1", "cfg", "{\"cash\":100}");
        var signal = new SignalRecord(Guid.NewGuid(), run.RunId, SignalType.Quant, "{\"action\":\"BUY\"}", null, "s1", 0m, T1);
        await db.DecisionLogService.RecordSignalAsync(signal);

        var barAvailable = "2026-01-06T22:00:00.0000000Z";
        var replaceStatements = new[]
        {
            $"INSERT OR REPLACE INTO market_bars (symbol, date, open, high, low, close, volume, adjusted_close, available_at, source, ingested_at) VALUES ('SPY', '2026-01-06', '580', '585', '579', '581', 1000, '581', '{barAvailable}', 'src', '{barAvailable}');",
            $"INSERT OR REPLACE INTO news_items (id, published_at, available_at, source, symbols_json, title, content, url, content_hash, ingested_at) VALUES ('n-1', '2026-01-06T21:55:00.0000000Z', '{barAvailable}', 'wire', '[\"SPY\"]', 'Overwritten', 'Overwritten body', NULL, '{news.ContentHash}', '{barAvailable}');",
            $"INSERT OR REPLACE INTO decision_runs (run_id, as_of, code_version, config_version, portfolio_snapshot_json, input_snapshot_hash, input_snapshot_manifest_json, created_at) VALUES ('{run.RunId:D}', '{barAvailable}', 'v999', 'cfg', '{{}}', '{run.InputSnapshotHash}', '{run.InputSnapshotManifestJson}', '{barAvailable}');",
            $"INSERT OR REPLACE INTO signals (signal_id, run_id, type, payload_json, raw_output, version, cost_usd, created_at) VALUES ('{signal.SignalId:D}', '{run.RunId:D}', 'Quant', '{{}}', NULL, 's999', '0', '{barAvailable}');",
            "INSERT OR REPLACE INTO schema_migrations (version, name, applied_at_utc) VALUES (1, 'tampered', '2026-01-06T22:00:00.0000000Z');"
        };

        await using var connection = await db.ConnectionFactory.CreateOpenConnectionAsync();
        foreach (var sql in replaceStatements)
        {
            await using var cmd = connection.CreateCommand();
            cmd.CommandText = sql;
            var ex = await Assert.ThrowsAsync<SqliteException>(() => cmd.ExecuteNonQueryAsync());
            Assert.Contains("append-only", ex.Message, StringComparison.OrdinalIgnoreCase);
        }

        // Verify original rows are completely intact in all 5 tables.
        var loadedBars = await db.DataRepository.GetMarketBarsAsOfAsync(T1);
        Assert.Equal(584m, Assert.Single(loadedBars).Close);

        var loadedNews = await db.DataRepository.GetNewsItemsAsOfAsync(T1);
        Assert.Equal("Original", Assert.Single(loadedNews).Title);

        var loadedRun = await db.DecisionLogRepository.GetDecisionRunAsync(run.RunId);
        Assert.NotNull(loadedRun);
        Assert.Equal("v1", loadedRun.CodeVersion);

        var loadedSignal = Assert.Single(await db.DecisionLogRepository.GetSignalsForRunAsync(run.RunId));
        Assert.Equal("s1", loadedSignal.Version);

        await using (var cmd = connection.CreateCommand())
        {
            cmd.CommandText = "SELECT name FROM schema_migrations WHERE version = 1;";
            Assert.Equal("001_M0_Initial", (string?)await cmd.ExecuteScalarAsync());
        }
    }

    [Fact]
    public async Task IngestedAt_IsSetBySystemClockAndCannotBeSpoofedByCaller()
    {
        var systemIngestTime = new DateTimeOffset(2026, 1, 6, 22, 5, 0, TimeSpan.Zero);
        var clock = new FixedTimeProvider(systemIngestTime);
        using var db = new TempSqliteDatabase(clock);
        await db.InitializeAsync();

        var spoofedTime = new DateTimeOffset(2000, 1, 1, 0, 0, 0, TimeSpan.Zero);
        var bar = new MarketBar("SPY", new DateOnly(2026, 1, 6), 580m, 585m, 579m, 584m, 1000, 584m, T1, "src", ingestedAtUtc: spoofedTime);
        var news = new NewsItem("n-1", T1.AddMinutes(-5), T1, "wire", ["SPY"], "Title", "Body", ingestedAtUtc: spoofedTime);

        await db.DataRepository.IngestMarketBarsAsync([bar]);
        await db.DataRepository.IngestNewsItemsAsync([news]);

        var loadedBar = Assert.Single(await db.DataRepository.GetMarketBarsAsOfAsync(T1));
        var loadedNews = Assert.Single(await db.DataRepository.GetNewsItemsAsOfAsync(T1));

        Assert.Equal(systemIngestTime.UtcTicks, loadedBar.IngestedAtUtc?.UtcTicks);
        Assert.Equal(systemIngestTime.UtcTicks, loadedNews.IngestedAtUtc?.UtcTicks);
    }

    [Fact]
    public async Task NewsItemTamperDetection_ThrowsWhenStoredContentHashDoesNotMatchLoadedRow()
    {
        using var db = new TempSqliteDatabase();
        await db.InitializeAsync();

        var item = new NewsItem("n-tamper", T1.AddMinutes(-5), T1, "wire", ["SPY"], "Original", "Original body");
        await db.DataRepository.IngestNewsItemsAsync([item]);

        // Verify valid load succeeds before tampering.
        var loaded = await db.DataRepository.GetNewsItemsAsOfAsync(T1);
        Assert.Single(loaded);
        Assert.Equal(item.ContentHash, loaded[0].ContentHash);

        // Drop the trigger in this isolated temp DB solely to simulate out-of-band storage corruption.
        await using (var connection = await db.ConnectionFactory.CreateOpenConnectionAsync())
        {
            await using var dropCmd = connection.CreateCommand();
            dropCmd.CommandText = "DROP TRIGGER trg_news_items_no_update;";
            await dropCmd.ExecuteNonQueryAsync();

            await using var tamperCmd = connection.CreateCommand();
            tamperCmd.CommandText = "UPDATE news_items SET title = 'Corrupted' WHERE id = 'n-tamper';";
            await tamperCmd.ExecuteNonQueryAsync();
        }

        await Assert.ThrowsAsync<InvalidOperationException>(() => db.DataRepository.GetNewsItemsAsOfAsync(T1));
    }

    private sealed class FixedTimeProvider(DateTimeOffset utcNow) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => utcNow;
    }
}
