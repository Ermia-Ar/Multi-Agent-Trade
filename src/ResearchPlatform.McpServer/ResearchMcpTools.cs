using System.ComponentModel;
using System.Globalization;
using System.Text.Json;
using ModelContextProtocol.Server;
using ResearchPlatform.Application.Ports;
using ResearchPlatform.Application.Services;
using ResearchPlatform.Domain.Common;
using ResearchPlatform.Domain.Entities;
using ResearchPlatform.Domain.Strategies;

namespace ResearchPlatform.McpServer;

/// <summary>
/// TDD §12 MCP Server tool surface.
/// Exposes EXACTLY 6 read/research tools.
/// Zero tools exist for submitting orders, bypassing RiskEngine, changing risk rules,
/// or resetting/disabling the Kill Switch.
/// </summary>
[McpServerToolType]
public sealed class ResearchMcpTools
{
    private readonly BacktestEngine _backtestEngine;
    private readonly ExperimentComparisonService _comparisonService;
    private readonly IPointInTimeDataRepository _dataRepository;
    private readonly IQuantSignalGenerator _xgBoostGenerator;
    private readonly LlmAssessmentService _llmService;
    private readonly IPortfolioRepository _portfolioRepository;
    private readonly IKillSwitchReader _killSwitchReader;
    private readonly IDecisionLogRepository _decisionLogRepository;
    private readonly IRiskLogRepository _riskLogRepository;
    private readonly ILlmCostRepository _llmCostRepository;

    public ResearchMcpTools(
        BacktestEngine backtestEngine,
        ExperimentComparisonService comparisonService,
        IPointInTimeDataRepository dataRepository,
        IQuantSignalGenerator xgBoostGenerator,
        LlmAssessmentService llmService,
        IPortfolioRepository portfolioRepository,
        IKillSwitchReader killSwitchReader,
        IDecisionLogRepository decisionLogRepository,
        IRiskLogRepository riskLogRepository,
        ILlmCostRepository llmCostRepository)
    {
        _backtestEngine = backtestEngine;
        _comparisonService = comparisonService;
        _dataRepository = dataRepository;
        _xgBoostGenerator = xgBoostGenerator;
        _llmService = llmService;
        _portfolioRepository = portfolioRepository;
        _killSwitchReader = killSwitchReader;
        _decisionLogRepository = decisionLogRepository;
        _riskLogRepository = riskLogRepository;
        _llmCostRepository = llmCostRepository;
    }

    [McpServerTool(Name = "run_backtest")]
    [Description("Runs a point-in-time backtest for a specified experimental arm (A0_SPY, A0_EW, A1, A2, A3, A4) and reports both 5 bps and 15 bps per-side cost metrics.")]
    public async Task<string> RunBacktestAsync(
        [Description("Experimental arm code: A0_SPY, A0_EW, A1, A2, A3, or A4.")] string arm,
        [Description("Start date in yyyy-MM-dd format.")] string from_date,
        [Description("End date in yyyy-MM-dd format.")] string to_date,
        CancellationToken ct = default)
    {
        var parsedArm = TradingUniverse.ParseArmCode(arm);
        var from = DateOnly.ParseExact(from_date.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture);
        var to = DateOnly.ParseExact(to_date.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture);
        var result = await _backtestEngine.RunAsync(parsedArm, from, to, ct: ct).ConfigureAwait(false);
        return JsonSerializer.Serialize(result);
    }

    [McpServerTool(Name = "compare_experiments")]
    [Description("Compares experimental arms (A0_SPY, A0_EW, A1, optionally A2, A3, A4) over identical dates/costs (5 bps & 15 bps) and evaluates the LLM Verdict Gate.")]
    public async Task<string> CompareExperimentsAsync(
        [Description("Start date in yyyy-MM-dd format.")] string from_date,
        [Description("End date in yyyy-MM-dd format.")] string to_date,
        [Description("Include walk-forward Python XGBoost arm A2 (slower).")] bool include_a2 = false,
        CancellationToken ct = default)
    {
        var from = DateOnly.ParseExact(from_date.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture);
        var to = DateOnly.ParseExact(to_date.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture);
        var report = await _comparisonService.CompareAllArmsAsync(from, to, include_a2, ct: ct).ConfigureAwait(false);
        return JsonSerializer.Serialize(report);
    }

    [McpServerTool(Name = "get_quant_signal")]
    [Description("Computes a strictly point-in-time quantitative signal (A1 Momentum 126d or A2 XGBoost h=5) for a symbol at an explicit UTC ISO-8601 as_of timestamp.")]
    public async Task<string> GetQuantSignalAsync(
        [Description("ETF symbol (SPY, TLT, GLD, EFA).")] string symbol,
        [Description("Explicit UTC ISO-8601 timestamp (e.g. 2026-01-06T22:00:00Z).")] string as_of,
        [Description("Quantitative arm: A1 or A2.")] string arm = "A1",
        CancellationToken ct = default)
    {
        var asOfUtc = UtcTimestamp.ParseExplicitOffsetUtc(as_of);
        var normalizedSym = symbol.Trim().ToUpperInvariant();
        var bars = await _dataRepository.GetMarketBarsAsOfAsync(asOfUtc, [normalizedSym], ct: ct).ConfigureAwait(false);
        var sortedBars = bars
            .GroupBy(b => b.Date)
            .Select(g => g.OrderByDescending(b => b.AvailableAtUtc.UtcTicks).First())
            .OrderBy(b => b.Date)
            .ToArray();

        var parsedArm = arm.Trim().ToUpperInvariant();
        var signal = parsedArm switch
        {
            "A1" => MomentumStrategy.Evaluate(Guid.NewGuid(), normalizedSym, asOfUtc, sortedBars),
            "A2" => await _xgBoostGenerator.GenerateSignalAsync(Guid.NewGuid(), normalizedSym, asOfUtc, sortedBars, ct).ConfigureAwait(false),
            _ => throw new ArgumentException($"Unsupported quant arm '{arm}'. Use 'A1' or 'A2'.", nameof(arm))
        };
        return JsonSerializer.Serialize(signal);
    }

    [McpServerTool(Name = "run_llm_assessment")]
    [Description("Runs a point-in-time TradingAgents v0.7.1 news-only assessment under hard USD budget caps (1 USD/day, 20 USD/month). Uses a labelled stub when no API key is configured.")]
    public async Task<string> RunLlmAssessmentAsync(
        [Description("ETF symbol (SPY, TLT, GLD, EFA).")] string symbol,
        [Description("Explicit UTC ISO-8601 timestamp (e.g. 2026-01-06T22:00:00Z).")] string as_of,
        CancellationToken ct = default)
    {
        var asOfUtc = UtcTimestamp.ParseExplicitOffsetUtc(as_of);
        var normalizedSym = symbol.Trim().ToUpperInvariant();
        var news = await _dataRepository.GetNewsItemsAsOfAsync(asOfUtc, [normalizedSym], ct: ct).ConfigureAwait(false);
        var res = await _llmService.RunAssessmentAsync(Guid.NewGuid(), normalizedSym, asOfUtc, news, ct).ConfigureAwait(false);
        return JsonSerializer.Serialize(res);
    }

    [McpServerTool(Name = "get_portfolio")]
    [Description("Returns the current simulated paper-trading portfolio account, positions, read-only Kill Switch status, and recent UTC LLM spend.")]
    public async Task<string> GetPortfolioAsync(CancellationToken ct = default)
    {
        var account = await _portfolioRepository.GetOrCreateAccountAsync(ExecutionEngine.DefaultAccountId, BacktestEngine.InitialCapitalUsd, ct).ConfigureAwait(false);
        var positions = await _portfolioRepository.GetPositionsAsync(ct).ConfigureAwait(false);
        var ks = await _killSwitchReader.GetKillSwitchStateAsync(ct).ConfigureAwait(false);
        var nowUtc = DateTimeOffset.UtcNow;
        var today = DateOnly.FromDateTime(nowUtc.UtcDateTime);
        var daySpend = await _llmCostRepository.GetUtcDaySpendAsync(today, ct).ConfigureAwait(false);
        var monthSpend = await _llmCostRepository.GetUtcMonthSpendAsync(today.Year, today.Month, ct).ConfigureAwait(false);

        return JsonSerializer.Serialize(new
        {
            mode = "SIMULATED_PAPER_TRADING_ONLY",
            account,
            positions,
            kill_switch = ks,
            llm_budget = new
            {
                utc_day_spend_usd = daySpend,
                daily_cap_usd = LlmBudgetGuard.HardDailyCapUsd,
                utc_month_spend_usd = monthSpend,
                monthly_cap_usd = LlmBudgetGuard.HardMonthlyCapUsd
            }
        });
    }

    [McpServerTool(Name = "get_decision_log")]
    [Description("Reads append-only decision log history (runs, snapshot manifests, signals, trade intents, and risk decisions).")]
    public async Task<string> GetDecisionLogAsync(
        [Description("Optional decision run UUID to inspect a single run in detail.")] string? run_id = null,
        [Description("Maximum number of runs to return (clamped 1..100).")] int limit = 20,
        CancellationToken ct = default)
    {
        var clamped = Math.Clamp(limit, 1, 100);
        if (!string.IsNullOrWhiteSpace(run_id))
        {
            var id = Guid.Parse(run_id.Trim());
            var run = await _decisionLogRepository.GetDecisionRunAsync(id, ct).ConfigureAwait(false);
            if (run is null)
            {
                return JsonSerializer.Serialize(new { found = false, run_id = id });
            }

            var signals = await _decisionLogRepository.GetSignalsForRunAsync(id, ct).ConfigureAwait(false);
            var intents = await _riskLogRepository.GetTradeIntentsForRunAsync(id, ct).ConfigureAwait(false);
            var riskDecisions = await _riskLogRepository.GetRiskDecisionsForRunAsync(id, ct).ConfigureAwait(false);
            return JsonSerializer.Serialize(new
            {
                found = true,
                run,
                signals,
                trade_intents = intents,
                risk_decisions = riskDecisions
            });
        }

        var runs = await _decisionLogRepository.GetDecisionRunsAsOfRangeAsync(ct: ct).ConfigureAwait(false);
        return JsonSerializer.Serialize(new
        {
            total = runs.Count,
            runs = runs.TakeLast(clamped).Reverse().ToArray()
        });
    }
}
