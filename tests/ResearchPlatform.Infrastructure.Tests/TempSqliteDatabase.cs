using Microsoft.Data.Sqlite;
using ResearchPlatform.Application.Services;
using ResearchPlatform.Infrastructure.Persistence;

namespace ResearchPlatform.Infrastructure.Tests;

internal sealed class TempSqliteDatabase : IDisposable
{
    public string DbPath { get; }
    public string ConnectionString { get; }
    public SqliteConnectionFactory ConnectionFactory { get; }
    public SqliteSchemaMigrator Migrator { get; }
    public SqlitePointInTimeDataRepository DataRepository { get; }
    public SqliteDecisionLogRepository DecisionLogRepository { get; }
    public SqliteOutcomeRepository OutcomeRepository { get; }
    public SqliteExperimentRepository ExperimentRepository { get; }
    public SqliteKillSwitchRepository KillSwitchRepository { get; }
    public SqliteRiskLogRepository RiskLogRepository { get; }
    public SqliteOrderRepository OrderRepository { get; }
    public SqlitePortfolioRepository PortfolioRepository { get; }
    public SqliteSimulatedBroker SimulatedBroker { get; }
    public DecisionLogService DecisionLogService { get; }

    public TempSqliteDatabase(TimeProvider? timeProvider = null)
    {
        DbPath = Path.Combine(Path.GetTempPath(), $"mat_tests_{Guid.NewGuid():N}.db");
        ConnectionString = new SqliteConnectionStringBuilder
        {
            DataSource = DbPath,
            Pooling = false
        }.ToString();

        ConnectionFactory = new SqliteConnectionFactory(ConnectionString);
        Migrator = new SqliteSchemaMigrator(ConnectionFactory, timeProvider);
        DataRepository = new SqlitePointInTimeDataRepository(ConnectionFactory, timeProvider);
        DecisionLogRepository = new SqliteDecisionLogRepository(ConnectionFactory);
        OutcomeRepository = new SqliteOutcomeRepository(ConnectionFactory);
        ExperimentRepository = new SqliteExperimentRepository(ConnectionFactory);
        KillSwitchRepository = new SqliteKillSwitchRepository(ConnectionFactory, timeProvider);
        RiskLogRepository = new SqliteRiskLogRepository(ConnectionFactory);
        OrderRepository = new SqliteOrderRepository(ConnectionFactory);
        PortfolioRepository = new SqlitePortfolioRepository(ConnectionFactory, timeProvider);
        SimulatedBroker = new SqliteSimulatedBroker(ConnectionFactory, timeProvider);
        DecisionLogService = new DecisionLogService(DataRepository, DecisionLogRepository, timeProvider);
    }

    public Task InitializeAsync() => Migrator.MigrateAsync();

    public static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "MultiAgentTrade.sln"))
                && Directory.Exists(Path.Combine(dir.FullName, "fixtures")))
            {
                return dir.FullName;
            }

            dir = dir.Parent;
        }

        throw new DirectoryNotFoundException(
            $"Could not locate repository root containing MultiAgentTrade.sln and fixtures/ from '{AppContext.BaseDirectory}'.");
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        TryDelete(DbPath);
        TryDelete(DbPath + "-wal");
        TryDelete(DbPath + "-shm");
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (IOException)
        {
            // Best-effort cleanup of temp test file.
        }
    }
}

internal sealed class TempDirectory : IDisposable
{
    public string Path { get; }

    public TempDirectory()
    {
        Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"mat_csv_tests_{Guid.NewGuid():N}");
        Directory.CreateDirectory(Path);
    }

    public string WriteFile(string fileName, string content)
    {
        var fullPath = System.IO.Path.Combine(Path, fileName);
        File.WriteAllText(fullPath, content);
        return fullPath;
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(Path))
            {
                Directory.Delete(Path, recursive: true);
            }
        }
        catch (IOException)
        {
            // Best-effort cleanup.
        }
    }
}
