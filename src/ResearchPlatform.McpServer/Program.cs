using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using ModelContextProtocol.Server;
using ResearchPlatform.Application.Ports;
using ResearchPlatform.Application.Services;
using ResearchPlatform.Infrastructure.Persistence;
using ResearchPlatform.Infrastructure.Python;
using ResearchPlatform.McpServer;

// Strict stdio MCP server: ALL logs MUST go to stderr so stdout carries pure JSON-RPC only.
var builder = Host.CreateApplicationBuilder(args);
builder.Logging.ClearProviders();
builder.Logging.AddConsole(options =>
{
    options.LogToStandardErrorThreshold = LogLevel.Trace;
});

var dbPath = Environment.GetEnvironmentVariable("RESEARCH_DB_PATH")
    ?? Path.Combine(AppContext.BaseDirectory, "research_platform.db");

var connectionString = new SqliteConnectionStringBuilder
{
    DataSource = dbPath,
    Pooling = false
}.ToString();

var connectionFactory = new SqliteConnectionFactory(connectionString);
var migrator = new SqliteSchemaMigrator(connectionFactory);
await migrator.MigrateAsync().ConfigureAwait(false);

// Register ONLY read/research services.
// NEVER register ExecutionEngine, ISimulatedBroker, or IManualKillSwitchAdmin in the MCP host!
builder.Services.AddSingleton(connectionFactory);
builder.Services.AddSingleton<IPointInTimeDataRepository, SqlitePointInTimeDataRepository>();
builder.Services.AddSingleton<IDecisionLogRepository, SqliteDecisionLogRepository>();
builder.Services.AddSingleton<IOutcomeRepository, SqliteOutcomeRepository>();
builder.Services.AddSingleton<IExperimentRepository, SqliteExperimentRepository>();
builder.Services.AddSingleton<IRiskLogRepository, SqliteRiskLogRepository>();
builder.Services.AddSingleton<IPortfolioRepository, SqlitePortfolioRepository>();
builder.Services.AddSingleton<ILlmCostRepository, SqliteLlmCostRepository>();
builder.Services.AddSingleton<IKillSwitchReader, SqliteKillSwitchRepository>();
builder.Services.AddSingleton<IQuantSignalGenerator, PythonXgBoostSignalGenerator>();
builder.Services.AddSingleton<ILlmAssessmentProvider, PythonTradingAgentsAdapter>();
builder.Services.AddSingleton<DecisionLogService>();
builder.Services.AddSingleton<LlmBudgetGuard>();
builder.Services.AddSingleton<LlmAssessmentService>();
builder.Services.AddSingleton<IBacktestLlmHook>(sp => sp.GetRequiredService<LlmAssessmentService>());
builder.Services.AddSingleton<IBacktestRiskHook, BacktestRiskRuleAdapter>();
builder.Services.AddSingleton<BacktestEngine>();
builder.Services.AddSingleton<ExperimentComparisonService>();

builder.Services
    .AddMcpServer()
    .WithStdioServerTransport()
    .WithToolsFromAssembly(typeof(ResearchMcpTools).Assembly);

await builder.Build().RunAsync().ConfigureAwait(false);
