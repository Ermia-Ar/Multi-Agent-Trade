using Microsoft.Data.Sqlite;
using ResearchPlatform.Domain.Common;

namespace ResearchPlatform.Infrastructure.Persistence;

/// <summary>
/// Applies idempotent versioned SQLite schema migrations for M0.
/// M0 creates only the 4 locked domain tables (market_bars, news_items, decision_runs, signals)
/// plus schema_migrations, with append-only UPDATE/DELETE triggers on all 5 tables.
/// </summary>
public sealed class SqliteSchemaMigrator
{
    public const int InitialMigrationVersion = 1;
    public const string InitialMigrationName = "001_M0_Initial";
    public const int ManifestAndIngestedAtMigrationVersion = 2;
    public const string ManifestAndIngestedAtMigrationName = "002_M0_SnapshotManifestAndIngestedAt";
    public const int BacktestAndOutcomesMigrationVersion = 3;
    public const string BacktestAndOutcomesMigrationName = "003_M1_BacktestAndOutcomes";
    public const int RiskExecutionMigrationVersion = 4;
    public const string RiskExecutionMigrationName = "004_M2_RiskExecutionAndBroker";
    public const int LlmBudgetMigrationVersion = 5;
    public const string LlmBudgetMigrationName = "005_M3_LlmBudgetAndForwardRuns";
    public const int LlmEndpointMetadataMigrationVersion = 6;
    public const string LlmEndpointMetadataMigrationName = "006_M4_LlmEndpointAndPricingMetadata";
    public const int LatestMigrationVersion = LlmEndpointMetadataMigrationVersion;

    private const string CreateSchemaMigrationsSql = """
        CREATE TABLE IF NOT EXISTS schema_migrations (
            version INTEGER PRIMARY KEY,
            name TEXT NOT NULL,
            applied_at_utc TEXT NOT NULL
        );
        """;

    private const string Migration001Sql = """
        CREATE TABLE market_bars (
            symbol TEXT NOT NULL,
            date TEXT NOT NULL,
            open TEXT NOT NULL,
            high TEXT NOT NULL,
            low TEXT NOT NULL,
            close TEXT NOT NULL,
            volume INTEGER NOT NULL,
            adjusted_close TEXT NOT NULL,
            available_at TEXT NOT NULL,
            source TEXT NOT NULL,
            PRIMARY KEY (symbol, date, source, available_at)
        );
        CREATE INDEX idx_market_bars_symbol_available ON market_bars(symbol, available_at);
        CREATE INDEX idx_market_bars_available ON market_bars(available_at);

        CREATE TABLE news_items (
            id TEXT NOT NULL,
            published_at TEXT NOT NULL,
            available_at TEXT NOT NULL,
            source TEXT NOT NULL,
            symbols_json TEXT NOT NULL,
            title TEXT NOT NULL,
            content TEXT NOT NULL,
            url TEXT NULL,
            content_hash TEXT NOT NULL,
            PRIMARY KEY (id, available_at)
        );
        CREATE INDEX idx_news_items_available ON news_items(available_at);
        CREATE INDEX idx_news_items_published ON news_items(published_at);

        CREATE TABLE decision_runs (
            run_id TEXT PRIMARY KEY,
            as_of TEXT NOT NULL,
            code_version TEXT NOT NULL,
            config_version TEXT NOT NULL,
            portfolio_snapshot_json TEXT NOT NULL,
            input_snapshot_hash TEXT NOT NULL,
            created_at TEXT NOT NULL
        );
        CREATE INDEX idx_decision_runs_as_of ON decision_runs(as_of);

        CREATE TABLE signals (
            signal_id TEXT PRIMARY KEY,
            run_id TEXT NOT NULL,
            type TEXT NOT NULL,
            payload_json TEXT NOT NULL,
            raw_output TEXT NULL,
            version TEXT NOT NULL,
            cost_usd TEXT NOT NULL,
            created_at TEXT NOT NULL,
            FOREIGN KEY (run_id) REFERENCES decision_runs(run_id)
        );
        CREATE INDEX idx_signals_run_id ON signals(run_id);

        CREATE TRIGGER trg_market_bars_no_update
        BEFORE UPDATE ON market_bars
        BEGIN
            SELECT RAISE(ABORT, 'Table market_bars is append-only');
        END;

        CREATE TRIGGER trg_market_bars_no_delete
        BEFORE DELETE ON market_bars
        BEGIN
            SELECT RAISE(ABORT, 'Table market_bars is append-only');
        END;

        CREATE TRIGGER trg_news_items_no_update
        BEFORE UPDATE ON news_items
        BEGIN
            SELECT RAISE(ABORT, 'Table news_items is append-only');
        END;

        CREATE TRIGGER trg_news_items_no_delete
        BEFORE DELETE ON news_items
        BEGIN
            SELECT RAISE(ABORT, 'Table news_items is append-only');
        END;

        CREATE TRIGGER trg_decision_runs_no_update
        BEFORE UPDATE ON decision_runs
        BEGIN
            SELECT RAISE(ABORT, 'Table decision_runs is append-only');
        END;

        CREATE TRIGGER trg_decision_runs_no_delete
        BEFORE DELETE ON decision_runs
        BEGIN
            SELECT RAISE(ABORT, 'Table decision_runs is append-only');
        END;

        CREATE TRIGGER trg_signals_no_update
        BEFORE UPDATE ON signals
        BEGIN
            SELECT RAISE(ABORT, 'Table signals is append-only');
        END;

        CREATE TRIGGER trg_signals_no_delete
        BEFORE DELETE ON signals
        BEGIN
            SELECT RAISE(ABORT, 'Table signals is append-only');
        END;
        """;

    private const string Migration002Sql = """
        ALTER TABLE market_bars
        ADD COLUMN ingested_at TEXT NOT NULL DEFAULT '1970-01-01T00:00:00.0000000Z';
        CREATE INDEX idx_market_bars_ingested_at ON market_bars(ingested_at);

        ALTER TABLE news_items
        ADD COLUMN ingested_at TEXT NOT NULL DEFAULT '1970-01-01T00:00:00.0000000Z';
        CREATE INDEX idx_news_items_ingested_at ON news_items(ingested_at);

        ALTER TABLE decision_runs
        ADD COLUMN input_snapshot_manifest_json TEXT NOT NULL DEFAULT '{"market_bars":[],"news_items":[]}';

        CREATE TRIGGER trg_schema_migrations_no_update
        BEFORE UPDATE ON schema_migrations
        BEGIN
            SELECT RAISE(ABORT, 'Table schema_migrations is append-only');
        END;

        CREATE TRIGGER trg_schema_migrations_no_delete
        BEFORE DELETE ON schema_migrations
        BEGIN
            SELECT RAISE(ABORT, 'Table schema_migrations is append-only');
        END;
        """;

    private const string Migration003Sql = """
        CREATE TABLE outcomes (
            outcome_id TEXT PRIMARY KEY,
            run_id TEXT NOT NULL,
            symbol TEXT NOT NULL,
            as_of TEXT NOT NULL,
            reference_date TEXT NOT NULL,
            return_1d TEXT NULL,
            return_5d TEXT NULL,
            return_20d TEXT NULL,
            was_rejected INTEGER NOT NULL,
            created_at TEXT NOT NULL,
            FOREIGN KEY (run_id) REFERENCES decision_runs(run_id)
        );
        CREATE INDEX idx_outcomes_run_id ON outcomes(run_id);
        CREATE INDEX idx_outcomes_symbol_ref_date ON outcomes(symbol, reference_date);

        CREATE TABLE experiment_runs (
            experiment_id TEXT PRIMARY KEY,
            arm TEXT NOT NULL,
            strategy_version TEXT NOT NULL,
            from_date TEXT NOT NULL,
            to_date TEXT NOT NULL,
            cost_bps TEXT NOT NULL,
            net_return TEXT NOT NULL,
            sharpe_ratio TEXT NOT NULL,
            max_drawdown TEXT NOT NULL,
            turnover TEXT NOT NULL,
            trading_cost_usd TEXT NOT NULL,
            llm_cost_usd TEXT NOT NULL,
            metrics_json TEXT NOT NULL,
            is_synthetic_data INTEGER NOT NULL,
            created_at TEXT NOT NULL
        );
        CREATE INDEX idx_experiment_runs_arm ON experiment_runs(arm);

        CREATE TRIGGER trg_outcomes_no_update
        BEFORE UPDATE ON outcomes
        BEGIN
            SELECT RAISE(ABORT, 'Table outcomes is append-only');
        END;

        CREATE TRIGGER trg_outcomes_no_delete
        BEFORE DELETE ON outcomes
        BEGIN
            SELECT RAISE(ABORT, 'Table outcomes is append-only');
        END;

        CREATE TRIGGER trg_experiment_runs_no_update
        BEFORE UPDATE ON experiment_runs
        BEGIN
            SELECT RAISE(ABORT, 'Table experiment_runs is append-only');
        END;

        CREATE TRIGGER trg_experiment_runs_no_delete
        BEFORE DELETE ON experiment_runs
        BEGIN
            SELECT RAISE(ABORT, 'Table experiment_runs is append-only');
        END;
        """;

    private const string Migration004Sql = """
        CREATE TABLE trade_intents (
            intent_id TEXT PRIMARY KEY,
            run_id TEXT NOT NULL,
            symbol TEXT NOT NULL,
            current_weight TEXT NOT NULL,
            target_weight TEXT NOT NULL,
            stop_distance_pct TEXT NULL,
            stop_price TEXT NULL,
            reason TEXT NOT NULL,
            created_at TEXT NOT NULL,
            FOREIGN KEY (run_id) REFERENCES decision_runs(run_id)
        );
        CREATE INDEX idx_trade_intents_run_id ON trade_intents(run_id);

        CREATE TABLE risk_decisions (
            intent_id TEXT PRIMARY KEY,
            approved INTEGER NOT NULL,
            approved_weight TEXT NOT NULL,
            violated_rules_json TEXT NOT NULL,
            decided_at TEXT NOT NULL,
            FOREIGN KEY (intent_id) REFERENCES trade_intents(intent_id)
        );

        CREATE TABLE orders (
            order_id TEXT PRIMARY KEY,
            idempotency_key TEXT NOT NULL UNIQUE,
            intent_id TEXT NOT NULL,
            symbol TEXT NOT NULL,
            side TEXT NOT NULL,
            quantity TEXT NOT NULL,
            expected_price TEXT NOT NULL,
            fill_price TEXT NULL,
            fee_usd TEXT NOT NULL,
            status TEXT NOT NULL,
            error_message TEXT NULL,
            created_at TEXT NOT NULL,
            FOREIGN KEY (intent_id) REFERENCES trade_intents(intent_id)
        );
        CREATE INDEX idx_orders_intent_id ON orders(intent_id);

        CREATE TABLE kill_switch_events (
            event_id TEXT PRIMARY KEY,
            action TEXT NOT NULL,
            trigger_type TEXT NOT NULL,
            reason TEXT NOT NULL,
            operator_name TEXT NULL,
            occurred_at TEXT NOT NULL
        );
        CREATE INDEX idx_kill_switch_events_occurred_at ON kill_switch_events(occurred_at);

        CREATE TABLE portfolio_accounts (
            account_id TEXT PRIMARY KEY,
            cash_usd TEXT NOT NULL,
            peak_equity_usd TEXT NOT NULL,
            consecutive_exec_errors INTEGER NOT NULL,
            updated_at TEXT NOT NULL
        );

        CREATE TABLE positions (
            symbol TEXT PRIMARY KEY,
            quantity TEXT NOT NULL,
            average_price TEXT NOT NULL,
            stop_price TEXT NULL,
            updated_at TEXT NOT NULL
        );

        CREATE TABLE broker_positions (
            symbol TEXT PRIMARY KEY,
            quantity TEXT NOT NULL,
            average_price TEXT NOT NULL,
            updated_at TEXT NOT NULL
        );

        CREATE TRIGGER trg_trade_intents_no_update
        BEFORE UPDATE ON trade_intents
        BEGIN
            SELECT RAISE(ABORT, 'Table trade_intents is append-only');
        END;

        CREATE TRIGGER trg_trade_intents_no_delete
        BEFORE DELETE ON trade_intents
        BEGIN
            SELECT RAISE(ABORT, 'Table trade_intents is append-only');
        END;

        CREATE TRIGGER trg_risk_decisions_no_update
        BEFORE UPDATE ON risk_decisions
        BEGIN
            SELECT RAISE(ABORT, 'Table risk_decisions is append-only');
        END;

        CREATE TRIGGER trg_risk_decisions_no_delete
        BEFORE DELETE ON risk_decisions
        BEGIN
            SELECT RAISE(ABORT, 'Table risk_decisions is append-only');
        END;

        CREATE TRIGGER trg_orders_no_update
        BEFORE UPDATE ON orders
        BEGIN
            SELECT RAISE(ABORT, 'Table orders is append-only');
        END;

        CREATE TRIGGER trg_orders_no_delete
        BEFORE DELETE ON orders
        BEGIN
            SELECT RAISE(ABORT, 'Table orders is append-only');
        END;

        CREATE TRIGGER trg_kill_switch_events_no_update
        BEFORE UPDATE ON kill_switch_events
        BEGIN
            SELECT RAISE(ABORT, 'Table kill_switch_events is append-only');
        END;

        CREATE TRIGGER trg_kill_switch_events_no_delete
        BEFORE DELETE ON kill_switch_events
        BEGIN
            SELECT RAISE(ABORT, 'Table kill_switch_events is append-only');
        END;
        """;

    private const string Migration005Sql = """
        CREATE TABLE llm_cost_ledger (
            entry_id TEXT PRIMARY KEY,
            run_id TEXT NULL,
            symbol TEXT NOT NULL,
            as_of TEXT NOT NULL,
            provider TEXT NOT NULL,
            model TEXT NOT NULL,
            prompt_version TEXT NOT NULL,
            status TEXT NOT NULL,
            cost_usd TEXT NOT NULL,
            is_stub INTEGER NOT NULL,
            recorded_at TEXT NOT NULL
        );
        CREATE INDEX idx_llm_cost_ledger_recorded_at ON llm_cost_ledger(recorded_at);

        CREATE TRIGGER trg_llm_cost_ledger_no_update
        BEFORE UPDATE ON llm_cost_ledger
        BEGIN
            SELECT RAISE(ABORT, 'Table llm_cost_ledger is append-only');
        END;

        CREATE TRIGGER trg_llm_cost_ledger_no_delete
        BEFORE DELETE ON llm_cost_ledger
        BEGIN
            SELECT RAISE(ABORT, 'Table llm_cost_ledger is append-only');
        END;
        """;

    private const string Migration006Sql = """
        ALTER TABLE llm_cost_ledger ADD COLUMN endpoint_host TEXT NULL;
        ALTER TABLE llm_cost_ledger ADD COLUMN input_usd_per_1m TEXT NULL;
        ALTER TABLE llm_cost_ledger ADD COLUMN output_usd_per_1m TEXT NULL;
        """;

    private static readonly MigrationDefinition[] Migrations =
    [
        new(InitialMigrationVersion, InitialMigrationName, Migration001Sql),
        new(ManifestAndIngestedAtMigrationVersion, ManifestAndIngestedAtMigrationName, Migration002Sql),
        new(BacktestAndOutcomesMigrationVersion, BacktestAndOutcomesMigrationName, Migration003Sql),
        new(RiskExecutionMigrationVersion, RiskExecutionMigrationName, Migration004Sql),
        new(LlmBudgetMigrationVersion, LlmBudgetMigrationName, Migration005Sql),
        new(LlmEndpointMetadataMigrationVersion, LlmEndpointMetadataMigrationName, Migration006Sql)
    ];

    private readonly SqliteConnectionFactory _connectionFactory;
    private readonly TimeProvider _timeProvider;

    public SqliteSchemaMigrator(SqliteConnectionFactory connectionFactory, TimeProvider? timeProvider = null)
    {
        ArgumentNullException.ThrowIfNull(connectionFactory);
        _connectionFactory = connectionFactory;
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    public Task MigrateAsync(CancellationToken ct = default) =>
        MigrateToVersionAsync(LatestMigrationVersion, ct);

    public async Task MigrateToVersionAsync(int targetVersion, CancellationToken ct = default)
    {
        if (targetVersion < InitialMigrationVersion || targetVersion > LatestMigrationVersion)
        {
            throw new ArgumentOutOfRangeException(
                nameof(targetVersion),
                targetVersion,
                $"Target migration version must be between {InitialMigrationVersion} and {LatestMigrationVersion}.");
        }

        await using var connection = await _connectionFactory.CreateOpenConnectionAsync(ct).ConfigureAwait(false);

        await using (var createMetaCommand = connection.CreateCommand())
        {
            createMetaCommand.CommandText = CreateSchemaMigrationsSql;
            await createMetaCommand.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }

        foreach (var migration in Migrations)
        {
            if (migration.Version > targetVersion)
            {
                break;
            }

            await using var transaction = (SqliteTransaction)await connection.BeginTransactionAsync(ct).ConfigureAwait(false);

            var alreadyApplied = await IsMigrationAppliedAsync(connection, transaction, migration.Version, ct)
                .ConfigureAwait(false);

            if (!alreadyApplied)
            {
                await using (var migrateCommand = connection.CreateCommand())
                {
                    migrateCommand.Transaction = transaction;
                    migrateCommand.CommandText = migration.Sql;
                    await migrateCommand.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
                }

                await using (var recordCommand = connection.CreateCommand())
                {
                    recordCommand.Transaction = transaction;
                    recordCommand.CommandText = """
                        INSERT INTO schema_migrations (version, name, applied_at_utc)
                        VALUES (@version, @name, @applied_at_utc);
                        """;
                    recordCommand.Parameters.AddWithValue("@version", migration.Version);
                    recordCommand.Parameters.AddWithValue("@name", migration.Name);
                    recordCommand.Parameters.AddWithValue(
                        "@applied_at_utc",
                        UtcTimestamp.FormatCanonicalUtc(_timeProvider.GetUtcNow()));
                    await recordCommand.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
                }
            }

            await transaction.CommitAsync(ct).ConfigureAwait(false);
        }
    }

    private static async Task<bool> IsMigrationAppliedAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        int version,
        CancellationToken ct)
    {
        await using var checkCommand = connection.CreateCommand();
        checkCommand.Transaction = transaction;
        checkCommand.CommandText = "SELECT COUNT(1) FROM schema_migrations WHERE version = @version;";
        checkCommand.Parameters.AddWithValue("@version", version);
        var result = await checkCommand.ExecuteScalarAsync(ct).ConfigureAwait(false);
        return Convert.ToInt64(result) > 0L;
    }

    private sealed record MigrationDefinition(int Version, string Name, string Sql);
}
