# Quantitative Research Platform — Summary, Open Questions & Implementation Plan (M0–M4)

Source of truth: `docs/TDD.md` (v0.1 Draft).

---

## 1. Executive Summary of `docs/TDD.md`

### Purpose & Research Question
This project is a **quantitative research and forward paper-trading platform** (strictly **not** a live trading bot). Its core scientific question is:

> *Does adding a multi-agent LLM layer (`TradingAgents`, focused on news and macro context) as a risk-reducing filter on top of a quantitative daily ETF swing strategy improve risk-adjusted performance **after deducting all trading and LLM API costs**?*

### MVP Scope & Non-Goals
- **In Scope:** Daily timeframe swing trading; Long/Flat only; simulated (paper) execution at next trading day's open; primary asset `SPY` alongside low-correlation ETFs (proposed: `TLT`, `GLD`, `EFA`); five experimental arms (`A0` Buy & Hold, `A1` Simple Momentum, `A2` XGBoost, `A3` TradingAgents-only experimental arm, `A4` Best Quant + TradingAgents).
- **Strictly Out of Scope:** Real-money execution, real broker or exchange integrations, leverage, short selling, intraday trading, and automatic strategy self-modification from recent PnL.

### Architecture & Daily Decision Lifecycle
- **Technology Stack:**
  - **Core Platform (`.NET 10` LTS, Clean Architecture):** Domain models, Point-in-Time data layer, Signal Aggregator, Portfolio Construction, Risk Engine, Execution Engine, Simulated Broker, Backtester, Performance Evaluation, and append-only Decision Log.
  - **Storage:** SQLite accessed exclusively behind repository interfaces.
  - **Python Services (Python 3.12):** Isolated strictly to `XGBoost` (walk-forward with purging and embargo) and `TradingAgents` (Technical Analyst disabled to prevent double-counting price features; News & Macro focus only).
  - **MCP Server (`.NET` official `ModelContextProtocol` C# SDK):** Local `stdio` research/observability server (all logs routed to `stderr`) exposing six read/evaluation tools (`run_backtest`, `compare_experiments`, `get_quant_signal`, `run_llm_assessment`, `get_portfolio`, `get_decision_log`).
- **Daily Decision Sequence:**
  1. After market close, input data is frozen at timestamp `as_of` (`available_at <= as_of`).
  2. Quantitative model (`QuantSignal`) and `TradingAgents` (`LlmAssessment`) evaluate independently.
  3. `Signal Aggregator` combines signals: in v1, the LLM may **only attenuate or veto entries/increases** (`SUPPORT = 1.0`, `CAUTION = 0.5`, `OPPOSE = 0.0`, `TIMEOUT/INVALID = 0.0` for new entries with error logged). It never initiates new trades and never blocks exits or risk reductions.
  4. `Portfolio Construction` emits `TradeIntent` records, each of which must pass through the `Risk Engine` (`RiskDecision`).
  5. Approved intents proceed to `Execution Engine` (idempotent, reconciled) and fill at the **next trading day's open** in `Simulated Broker`. Both approved and rejected intents—along with raw LLM responses and subsequent `1d`/`5d`/`20d` counterfactual outcomes—are recorded in an **append-only Decision Log**.

### Hard Invariants
1. **No Real Money / No Real Brokers:** Simulated execution only across the entire codebase.
2. **Non-Bypassable Risk Engine & Manual Kill Switch:** Every order passes through `Risk Engine`. Neither the LLM nor any MCP tool has any interface to submit orders, bypass risk checks, alter risk thresholds, or reset/disable the `Kill Switch` (reset is manual operator action only).
3. **Strict Point-in-Time Isolation:** Decisions at `as_of` may only observe records satisfying `available_at <= as_of` (never relying solely on bar `date` or news `published_at`).
4. **Secrets Hygiene:** All secrets/API keys load exclusively from environment variables and are redacted/excluded from logs, SQLite payloads, and git history.

---

## 2. Locked M0 Decisions & Deferred Open Questions

Per the project rules, no unstated requirements will be invented. **Group A** decisions are locked for M0 and **Group B** decisions are now locked for M1–M4.

### Locked Decisions for M0 (Group A — `Point-in-Time Ingestion & Decision Log`)

1. **`NewsItem` payload fields (`TDD §6`):**
   `NewsItem` stores `id`, `published_at`, `available_at`, `source`, `symbols`, `title`, `content`, optional `url`, and a **system-computed `content_hash`** (SHA-256 hex over canonical normalized fields). External callers and CSV files must never supply or be trusted for `content_hash`.
2. **Timestamp & `available_at` rules (`TDD §3, §6`):**
   Both `MarketBar` and `NewsItem` require `available_at` (and `published_at` on `NewsItem`) as an ISO-8601 timestamp with an explicit UTC offset (`±HH:MM`) or `Z`. Rows missing an explicit offset or naive timestamps are rejected. All timestamps are stored and compared strictly in UTC.
3. **Append-only revisions & duplicate ingestion behavior (`TDD §6`):**
   Revisions are append-only, keyed by `(symbol, date, source, available_at)` for `MarketBar` and `(id, available_at)` for `NewsItem`. Identical re-ingestion of an existing key is skipped idempotently; re-ingesting the same key with different content is rejected with an error. Point-in-time queries at `as_of` return the latest revision satisfying `available_at <= as_of`.
4. **M0 SQLite table scope (`TDD §6, §10`):**
   M0 creates **only** the 4 domain tables `MarketBar`, `NewsItem`, `DecisionRun`, and `Signal` (plus `schema_migrations` for versioned schema migrations). Remaining tables (`TradeIntent`, `RiskDecision`, `Order`/`Fill`, `Position`, and `Outcome`) are added via versioned migrations in the milestones that use them.
5. **M0 Hardening (`002_M0_SnapshotManifestAndIngestedAt`):**
   Every `DecisionRun` persists the full `SnapshotManifest` (exact record keys and content hashes) and reconstructs strictly from the manifest without caller-supplied filters. `market_bars` and `news_items` carry a system-set `ingested_at` timestamp. `PRAGMA foreign_keys = ON;` and `PRAGMA recursive_triggers = ON;` are enabled on every SQLite connection, blocking `INSERT OR REPLACE` overwrites across all tables (including `schema_migrations`).

### Locked Decisions for M1–M4 (Group B — From `TDD §5, §7, §9, §11, §12`)

6. **ETF Universe & Execution Timing (`TDD §1, §3, §9`):**
   `SPY`, `TLT`, `GLD`, `EFA`. Long/Flat only. Weekly rebalance (last trading day of ISO week). All fills executed at **next trading day's open**.
7. **Uniform Fee & Slippage Assumptions (`TDD §9`):**
   **5 bps per side** as primary cost assumption; **15 bps per side** also reported alongside every backtest and arm comparison.
8. **Baseline & ML Arms (`TDD §4, §9`):**
   - `A0`: `SPY` buy-and-hold (`A0_SPY`) and equal-weight basket across universe (`A0_EW`) as the main benchmark.
   - `A1`: Simple Momentum — `LONG` if 126-day adjusted close return > 0, else `FLAT`.
   - `A2`: XGBoost — `horizon_days = 5`, `LONG` if predicted probability `p > 0.5`, else `FLAT`. Strict walk-forward training with purging (`horizon_days = 5`) and embargo (`embargo_days = 5`), fixed pre-specified hyperparameters (**no tuning on test periods**).
9. **Position Sizing & Risk Rules (`TDD §7`):**
   - Sizing (`A1`–`A4`): `min(25%, 1% / stop_distance_pct)` where `stop = 2 * ATR(20)`, checked at daily close, exiting at next trading day's open.
   - Risk limits per TDD §7: max `30%` per ETF, max `100%` total exposure, `1%` capital risk per trade, `10%` drawdown entry halt (exits/reductions permitted), `15%` drawdown Kill Switch activation.
   - **Stale data rule:** missing the latest expected trading day bar for a symbol blocks new entries/increases (exits/reductions permitted).
   - **Kill Switch:** activated on drawdown `>= 15%`, portfolio reconciliation mismatch, **3 consecutive execution errors**, or manual operator command. Freezes existing positions; **manual reset only**.
10. **Signal Aggregation (`TDD §5, §9`):**
    - `A4` (`Best Quant + TradingAgents`): LLM multiplier (`SUPPORT = 1.0`, `CAUTION = 0.5`, `OPPOSE = 0.0`, `TIMEOUT/INVALID = 0.0`) applies **only to the positive increase in weight** (`w_curr + mult * (w_quant - w_curr)`). Never initiates new trades and never blocks exits/reductions.
    - `A3` (`TradingAgents-only`): `SUPPORT` = full sized weight, `CAUTION` = half sized weight, `OPPOSE` = `0`, `TIMEOUT`/`INVALID` = keep current weight.
11. **LLM Configuration, Budget Caps & Stub Mode (`TDD §8`):**
    - Provider, model, and API key come strictly from environment variables (`LLM_PROVIDER`, `LLM_MODEL`, `LLM_API_KEY` or provider fallback `OPENAI_API_KEY` / `ANTHROPIC_API_KEY` / `GOOGLE_API_KEY`).
    - Hard USD cost caps enforced in SQLite before every call: **1.00 USD/day** and **20.00 USD/month**.
    - Without an API key, the adapter runs in a clearly labelled deterministic **stub** mode (`cost_usd = 0.0`, `is_stub = true`).
    - **TradingAgents pinning note:** Upstream `TauricResearch/TradingAgents` migrated to TypeScript in `v1.0.0` (requiring a Tauric API key). Per the Python architecture requirement, this platform pins the final Python release **`v0.7.1`** (commit `c4544913a14ed3df5f1ed7b9e8483270ce20682a`) with `selected_analysts=("news",)` and a local `point_in_time_local` vendor so no external or future data leaks.
12. **LLM Verdict Gate (`TDD §10`):**
    Evaluated only after **`>= 6 months` (180 calendar days)** AND **`>= 30` LLM-scaled entries**:
    - **`KEEP`**: net Sharpe `>=` quant Sharpe `+ 0.2`, max drawdown not worse (`A4.MaxDrawdown <= Quant.MaxDrawdown`), and mean 5-day return of LLM-rejected entries `<` mean 5-day return of LLM-approved entries.
    - **`REMOVE`**: net return AND net Sharpe are both lower than the standalone quant arm.
    - **`INCONCLUSIVE` (extend paper trading)**: otherwise, or when sample thresholds are not met.
13. **MCP Server & Antigravity Integration (`TDD §12`):**
    Implement the 6-tool stdio MCP server using the official C# SDK (`ModelContextProtocol` `2.5.0`), logging strictly to `stderr`, plus Antigravity plugin/MCP configuration and workspace skill under `.agents/`.

*(Note on `TDD §11` items regarding live brokers, sanctions, and tokenized equities: per Hard Rule 1, real-money execution and broker/exchange integrations are permanently excluded from this codebase.)*

---

## 3. Clean Architecture & Repository Layout

Target runtime: **`.NET 10` (`net10.0`, latest LTS)** + **SQLite** + **Python 3.12** (strictly for `XGBoost` and `TradingAgents`).

```text
Multi-Agent-Trade/
├── docs/
│   ├── TDD.md
│   └── PLAN.md
├── src/
│   ├── ResearchPlatform.Domain/          # Pure entities, value objects, contracts, Risk & Aggregator policies (0 infra deps)
│   ├── ResearchPlatform.Application/     # Use-case orchestrators, ports/interfaces, AsOf point-in-time query guard
│   ├── ResearchPlatform.Infrastructure/  # SQLite repositories (append-only triggers), CSV providers, Python adapters, env secrets
│   ├── ResearchPlatform.Cli/             # Headless CLI for ingestion, backtests, daily forward runs, manual-only Kill Switch admin
│   └── ResearchPlatform.McpServer/       # Official C# MCP SDK stdio server (6 read/research tools only; logs to stderr)
├── python/
│   ├── xgboost_service/                  # Walk-forward + Purging + Embargo XGBoost pipeline (M1)
│   └── trading_agents_service/           # TradingAgents wrapper (Tech Analyst off, News/Macro only, cost metering) (M3)
├── fixtures/                             # Deterministic CSV fixtures for MarketBar and NewsItem (M0+)
└── tests/
    ├── ResearchPlatform.Domain.Tests/
    ├── ResearchPlatform.Application.Tests/
    ├── ResearchPlatform.Infrastructure.Tests/
    └── ResearchPlatform.McpServer.Tests/
```

### Key Architectural Guardrails
- **Point-in-Time Enforcement by Construction:** Repository read methods do not expose "get latest" or unfiltered queries to strategy/decision code; every decision-path query requires an explicit `AsOfTimestamp` (UTC) and filters `WHERE available_at <= @as_of` in parameterized SQL, backed by an application-level assertion that rejects any record with `available_at > as_of`.
- **Database-Enforced Append-Only Decision Log:** Decision tables (`DecisionRun`, `Signal` in M0; `TradeIntent` and `RiskDecision` when added in later milestone migrations) have no update/delete repository methods **and** define SQLite `BEFORE UPDATE` and `BEFORE DELETE` triggers calling `RAISE(ABORT, 'Decision log is append-only')`.
- **Unreachable Risk/Execution Mutation from MCP & LLM:** `ResearchPlatform.McpServer` references only read/evaluation application interfaces. Order placement, risk configuration, and Kill Switch reset methods exist solely in internal core/operator CLI assemblies not injected into MCP or LLM adapters.

---

## 4. Milestone Implementation Plan (M0–M4)

### Milestone M0 — Point-in-Time Data Ingestion & Append-Only Decision Log
**Goal & Pass Criterion (`TDD §10`):** Ingest market bars and news items with point-in-time availability metadata and persist an immutable, append-only Decision Log such that **every decision and its exact point-in-time input view are deterministically reproducible**, with zero future-data leakage.

1. **Domain Layer (`ResearchPlatform.Domain`):**
   - Define immutable records/value objects aligned with `TDD §4` and `TDD §6`: `MarketBar`, `NewsItem`, `DecisionRun`, `QuantSignal`, `LlmAssessment`, and `SignalRecord` (storing typed payload, version, cost in USD, and optional raw LLM output). `TradeIntent`, `RiskDecision`, `Order`/`Fill`, `Position`, and `Outcome` are deferred to the milestone migrations that use them.
   - Enforce strict ISO-8601 UTC timestamp validation (explicit `±HH:MM` offset or `Z`; all timestamps normalized and compared in UTC) for `available_at`, `published_at`, and `as_of`, plus system-computed canonical SHA-256 content hashing for `NewsItem` (never trusted from CSV/caller input) and point-in-time input snapshots.
2. **Application Layer (`ResearchPlatform.Application`):**
   - Define data-source ports `IMarketDataProvider` and `INewsDataProvider` (decoupling ingestion from CSV vs future external APIs).
   - Define storage ports `IPointInTimeDataRepository` and `IDecisionLogRepository`.
   - Implement `DataIngestionService` (validating timestamps, computing content hashes, persisting via repository with append-only revision semantics).
   - Implement `PointInTimeContextBuilder` / decision-recording workflow that freezes visible `MarketBar` and `NewsItem` sets strictly at the latest revision with `available_at <= as_of`, computes a deterministic snapshot manifest/hash, records `DecisionRun` (`run_id`, `as_of`, `code_version`, `config_version`, `portfolio_snapshot`, `input_snapshot_hash`), appends `Signal` records, and supports `ReconstructDecisionAsync(run_id)` to verify reproducibility against historical `as_of`.
3. **Infrastructure Layer (`ResearchPlatform.Infrastructure`):**
   - Implement `CsvMarketDataProvider` and `CsvNewsDataProvider` with deterministic CSV fixtures under `fixtures/`.
   - Implement versioned SQLite migrations (`Microsoft.Data.Sqlite` with `schema_migrations`) creating **only** the 4 M0 domain tables (`MarketBar`, `NewsItem`, `DecisionRun`, `Signal`), composite revision keys `(symbol, date, source, available_at)` and `(id, available_at)`, indexes on `(symbol, available_at)` and `(available_at)`, and SQLite `BEFORE UPDATE` / `BEFORE DELETE` triggers enforcing append-only immutability on `DecisionRun` and `Signal`.
   - Implement environment-variable configuration reader with secret redaction helpers.
4. **M0 Verification & Tests (`xUnit`):**
   - **Future-data non-leakage test (mandatory):** Ingest records before, at, and after `as_of`—specifically including **late-arriving / backdated** bars and news items where `date <= as_of` or `published_at <= as_of` **but `available_at > as_of`**—and prove they are completely excluded from the `as_of` snapshot and decision run.
   - **Revision & duplicate ingestion test:** Verify identical re-ingestion is skipped idempotently, same revision key with different content is rejected, earlier `as_of` sees the initial record, and later `as_of` sees the latest revision with `available_at <= as_of`.
   - **Post-hoc ingestion reproducibility test:** Record a `DecisionRun` at `t1`, subsequently ingest future bars/news (`available_at > t1`), re-query/reconstruct `run_id` at `t1`, and verify identical input hashes and reconstructed inputs.
   - **Append-only immutability test:** Verify any attempted `UPDATE` or `DELETE` against SQLite `DecisionRun` / `Signal` tables fails.
   - **CSV ingestion & boundary test:** Verify inclusive boundary (`available_at == as_of` included; `available_at == as_of + 1 tick` excluded), explicit UTC offset parsing (rejecting naive timestamps), system-computed `content_hash`, and malformed-row rejection.

---

### Milestone M1 — Backtester & Quantitative Baselines (`A0`, `A1`, `A2`)
**Goal & Pass Criterion (`TDD §9, §10`):** Pass automated look-ahead bias tests and benchmark `XGBoost` (`A2`) fairly against Buy & Hold (`A0`) and Simple Momentum (`A1`) under identical costs, slippage, and next-open execution timing.

1. **Daily Event-Driven Backtester (`.NET`):**
   - Step chronologically across trading dates: freeze point-in-time view after close (`as_of`) -> generate `QuantSignal` -> build target weights -> simulate fills at **next trading day's open** applying uniform commission and slippage -> record `DecisionRun` and offline `Outcome` (`return_1d`, `return_5d`, `return_20d`).
   - Isolate `Outcome` storage so forward returns are strictly write/eval-only and unreachable from `IPointInTimeDataRepository`.
2. **Experimental Arms `A0`–`A2`:**
   - `A0`: Buy & Hold (`SPY` standalone and equal-weight ETF universe).
   - `A1`: Simple Momentum strategy in C# emitting `QuantSignal`.
   - `A2`: Isolated Python `xgboost_service` implementing Walk-Forward training/inference with **Purging** and **Embargo** across overlapping `horizon_days` windows, invoked via strict JSON contract (`QuantSignal`).
3. **Evaluation & Tests:**
   - Compute Section 9 metrics: Net Return, Sharpe Ratio, Max Drawdown, Turnover, Total Costs, and `1d`/`5d`/`20d` signal accuracy.
   - **Truncation / perturbation look-ahead test:** Prove that perturbing or deleting all bars after `as_of` yields bit-identical `QuantSignal`s and `DecisionRun`s at `as_of` across `A0`, `A1`, and `A2`.

---

### Milestone M2 — Risk Engine, Execution Engine & Simulated Broker
**Goal & Pass Criterion (`TDD §7, §8, §10`):** All risk rules, order idempotency, state reconciliation, and failure/Kill Switch scenarios pass automated tests; zero orders can bypass `Risk Engine`.

1. **Deterministic `Risk Engine` (`ResearchPlatform.Domain`):**
   - Enforce per-ETF max weight (`30%`), max total exposure (`100%`, Long/Flat only), `1%` capital risk-to-stop per trade, `10%` drawdown new-entry halt (while permitting exits/reductions), `15%` drawdown Kill Switch activation, and stale/incomplete data entry halt.
   - Produce auditable `RiskDecision` (`intent_id`, `approved`, `approved_weight`, `violated_rules`).
2. **`Kill Switch` State Machine & Manual-Only Reset:**
   - Persistent SQLite state triggered by drawdown `>= 15%`, pre-execution portfolio reconciliation mismatch, consecutive execution failures, or manual CLI command.
   - Blocks both `Risk Engine` approvals and `Execution Engine` submissions immediately; reset exposed **only** via operator CLI confirmation command.
3. **`Execution Engine`, `Simulated Broker` & Counterfactual Logging:**
   - Enforce `idempotency_key` deduplication on `Order` submission so retries never double-fill.
   - Reconcile internal `Position` state against `Simulated Broker` state prior to every execution batch; trigger `Kill Switch` on mismatch.
   - Compute and log counterfactual `Outcome` (`1d`, `5d`, `20d`) for **rejected** `TradeIntent`s alongside executed trades.
4. **Tests:**
   - Exhaustive unit/integration tests for every risk rule boundary, duplicate `idempotency_key` retries, position-mismatch fault injection, consecutive execution errors, and Kill Switch persistence across process restarts.

---

### Milestone M3 — `TradingAgents` Integration, Forward Logging & `.NET` MCP Server
**Goal & Pass Criterion (`TDD §5, §8, §10, §12`):** Schema-valid `LlmAssessment` outputs (plus raw responses) logged forward within hard daily/monthly USD cost caps, integrated via `Signal Aggregator`, and observable through the read-only `.NET` MCP Server.

*(Note per `TDD §10`: Forward logging of `TradingAgents` assessments can begin in shadow/log-only mode as soon as the M3 Python wrapper and cost-cap guard are ready, to maximize forward sample size.)*

1. **Python `trading_agents_service`:**
   - Disable Technical Analyst (no price feature double-counting); run News/Macro assessment strictly on point-in-time `NewsItem` records (`available_at <= as_of`).
   - Isolate untrusted news text inside delimited data blocks; validate structured output strictly against `LlmAssessment` JSON schema (`TIMEOUT` or `INVALID` on failure, never throwing unlogged errors).
   - Load LLM API keys exclusively from environment variables; redact secrets from all logs and errors.
2. **Cost-Cap Guard & `Signal Aggregator` (`.NET`):**
   - Track cumulative daily and monthly `cost_usd` in SQLite before every LLM call; refuse calls that would breach caps and emit controlled degraded status (`0.0` entry multiplier, logged).
   - Implement `Signal Aggregator` (`SUPPORT -> 1.0`, `CAUTION -> 0.5`, `OPPOSE -> 0.0`, `TIMEOUT/INVALID -> 0.0` for new entries), guaranteeing the LLM never initiates trades and never blocks exits or risk reductions.
   - Wire experimental arm `A3` (isolated) and `A4` (best quant model + `TradingAgents`), deducting `cost_usd` from net strategy performance.
3. **`.NET` MCP Server (`ResearchPlatform.McpServer`):**
   - Built with the official C# `ModelContextProtocol` SDK over `stdio` transport; configure `ILogger` exclusively to `stderr`.
   - Expose **only** the 6 `TDD §12` tools: `run_backtest`, `compare_experiments`, `get_quant_signal`, `run_llm_assessment` (subject to cost cap), `get_portfolio`, `get_decision_log`.
   - Architectural & reflection tests proving zero tools or DI bindings exist for order submission, risk-rule mutation, or Kill Switch reset.

---

### Milestone M4 — 6-Month Forward Paper Trading & Comparative Evaluation
**Goal & Pass Criterion (`TDD §9, §10`):** Complete at least 6 months of auditable forward paper trading and produce the definitive Section 9 comparative report and LLM keep/remove verdict.

1. **Scheduled Daily Forward Runner & Operational Hygiene:**
   - Automated post-close daily pipeline executing `A0`–`A4` paper runs against frozen `as_of` snapshots, next-open simulated fills, reconciliation checks, and rolling `1d`/`5d`/`20d` outcome back-fills.
   - Daily health, staleness, budget consumption, and audit-integrity checks.
2. **Comparative Experiment Report & LLM Keep/Drop Gate:**
   - Generate reproducible side-by-side reports across `A0`–`A4` (via CLI and `compare_experiments` MCP tool): Net Return (after fees, slippage, and LLM API USD spend), Sharpe, Max Drawdown, Turnover, 1d/5d/20d accuracy, and **counterfactual comparison of LLM-rejected/scaled trades vs LLM-approved trades**.
   - Apply the `TDD §10` **LLM Removal Criterion**: if `A4` (net of all costs) fails to outperform the standalone quant arm, or if LLM-rejected trades do not underperform LLM-approved trades, recommend removing the LLM layer; if statistically inconclusive at 6 months, extend paper trading (never deploying real capital).
