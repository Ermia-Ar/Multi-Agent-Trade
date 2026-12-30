---
name: multi-agent-trade-research
description: >-
  Use this skill when conducting point-in-time ETF quantitative research, running
  backtests (A0-A4), inspecting simulated paper-trading portfolios, reviewing decision
  logs, or evaluating the TradingAgents LLM Verdict Gate in Multi-Agent-Trade.
---

# Multi-Agent-Trade Research Workflow

This platform is strictly a **research and paper-trading platform** (zero real-money
execution or live broker integration).

## Available MCP Tools (Read & Research Only)

- `run_backtest(arm, from_date, to_date)` — runs `A0_SPY`, `A0_EW`, `A1`, `A2`, `A3`, or `A4`
  and reports both **5 bps** (primary) and **15 bps** (sensitivity) per-side costs.
- `compare_experiments(from_date, to_date, include_a2)` — compares arms side-by-side and
  evaluates the LLM Verdict Gate (`>= 180` calendar days and `>= 30` LLM-scaled entries).
- `get_quant_signal(symbol, as_of, arm)` — point-in-time `A1` (126d momentum) or `A2`
  (walk-forward XGBoost h=5) signal at explicit UTC ISO-8601 `as_of`.
- `run_llm_assessment(symbol, as_of)` — runs `TradingAgents v0.7.1` news-only assessment
  (default provider `openai_compatible` via `LLM_BASE_URL`, `LLM_API_KEY`, `LLM_MODEL`,
  `LLM_INPUT_USD_PER_1M`, `LLM_OUTPUT_USD_PER_1M`) under hard `1.00 USD/day` and `20.00 USD/month`
  caps (uses labelled stub when unconfigured).
- `get_portfolio()` — reads simulated cash, positions, read-only Kill Switch state, and LLM spend.
- `get_decision_log(run_id, limit)` — inspects append-only runs, snapshot manifests, signals,
  trade intents, and risk decisions.

## Safety Rules

- Never attempt to bypass the Risk Engine, alter risk thresholds, or reset the Kill Switch
  via MCP or LLM outputs. Kill Switch reset is a manual operator CLI action only:
  `dotnet run --project src/ResearchPlatform.Cli -- kill-switch reset --db <path> --operator <name> --reason <text>`.
- Verify any new OpenAI-compatible endpoint/model with:
  `dotnet run --project src/ResearchPlatform.Cli -- llm-smoke-test [--db <path>]`.
- Always label results run on synthetic test fixtures as `synthetic_test_only` and draw no
  real performance conclusions from them.
- Pass explicit UTC offsets (`Z` or `±HH:MM`) for all `as_of` timestamps.
