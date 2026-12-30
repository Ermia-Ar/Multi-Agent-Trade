"""Tests for walk-forward XGBoost service (purging, embargo, look-ahead safety, determinism).

All price series generated in this file are SYNTHETIC TEST DATA ONLY — no real market claims.
"""

from __future__ import annotations

import datetime as dt
import json
import math
import subprocess
import sys
from pathlib import Path

SERVICE_DIR = Path(__file__).resolve().parent.parent
sys.path.insert(0, str(SERVICE_DIR))

from model import (  # noqa: E402
    DEFAULT_EMBARGO_DAYS,
    DEFAULT_FEATURE_WARMUP,
    DEFAULT_HORIZON_DAYS,
    STRATEGY_VERSION,
    build_batch_signals,
    build_quant_signal,
    get_purged_train_indices,
    parse_bars,
    predict_at_index,
)


def _generate_synthetic_bars(count: int = 260, seed_offset: float = 0.0) -> list[dict]:
    """Generates deterministic SYNTHETIC TEST ONLY daily OHLCV bars."""
    bars = []
    price = 100.0
    d = dt.date(2024, 1, 2)
    i = 0
    while len(bars) < count:
        if d.weekday() < 5:
            drift = 0.0012 * math.sin(i * 0.17 + seed_offset) + 0.0004 * math.cos(i * 0.07)
            open_p = price * (1.0 + 0.0005 * math.sin(i * 0.5))
            close_p = open_p * (1.0 + drift + 0.004 * math.sin(i * 0.43 + seed_offset))
            high_p = max(open_p, close_p) * 1.005
            low_p = min(open_p, close_p) * 0.995
            vol = 1_000_000 + int(200_000 * abs(math.sin(i * 0.3)))
            bars.append({
                "date": d.isoformat(),
                "open": round(open_p, 4),
                "high": round(high_p, 4),
                "low": round(low_p, 4),
                "close": round(close_p, 4),
                "volume": vol,
                "adjusted_close": round(close_p, 4),
            })
            price = close_p
            i += 1
        d += dt.timedelta(days=1)
    return bars


def test_purging_and_embargo_indices_never_overlap_test_window() -> None:
    test_idx = 220
    indices = get_purged_train_indices(
        test_index=test_idx,
        horizon_days=DEFAULT_HORIZON_DAYS,
        embargo_days=DEFAULT_EMBARGO_DAYS,
        feature_warmup=DEFAULT_FEATURE_WARMUP,
    )
    assert indices
    for idx in indices:
        assert idx >= DEFAULT_FEATURE_WARMUP
        assert idx + DEFAULT_HORIZON_DAYS + DEFAULT_EMBARGO_DAYS <= test_idx
    assert max(indices) == test_idx - DEFAULT_HORIZON_DAYS - DEFAULT_EMBARGO_DAYS


def test_look_ahead_perturbation_cannot_change_past_prediction() -> None:
    raw_bars = _generate_synthetic_bars(280)
    cutoff = 230

    perturbed_bars = [dict(b) for b in raw_bars]
    for i in range(cutoff + 1, len(perturbed_bars)):
        perturbed_bars[i]["open"] *= 10.0
        perturbed_bars[i]["high"] *= 12.0
        perturbed_bars[i]["low"] *= 8.0
        perturbed_bars[i]["close"] *= 11.0
        perturbed_bars[i]["adjusted_close"] *= 11.0
        perturbed_bars[i]["volume"] *= 50

    orig_result = predict_at_index(parse_bars(raw_bars), cutoff)
    pert_result = predict_at_index(parse_bars(perturbed_bars), cutoff)
    trunc_result = predict_at_index(parse_bars(raw_bars[: cutoff + 1]), cutoff)

    assert orig_result == pert_result
    assert orig_result == trunc_result
    assert orig_result[2] > 60
    assert 0.0 < orig_result[1] < 1.0


def test_build_quant_signal_contract_and_determinism() -> None:
    bars = _generate_synthetic_bars(240)
    payload = {
        "run_id": "11111111-1111-1111-1111-111111111111",
        "symbol": "spy",
        "as_of": "2024-12-02T22:00:00.0000000Z",
        "horizon_days": 5,
        "embargo_days": 5,
        "bars": bars,
    }
    res1 = build_quant_signal(payload)
    res2 = build_quant_signal(payload)

    assert res1 == res2
    assert set(res1.keys()) == {
        "run_id", "symbol", "as_of", "action", "score", "horizon_days", "strategy_version"
    }
    assert res1["symbol"] == "SPY"
    assert res1["horizon_days"] == 5
    assert res1["strategy_version"] == STRATEGY_VERSION
    assert 0.0 <= res1["score"] <= 1.0
    assert res1["action"] == ("LONG" if res1["score"] > 0.5 else "FLAT")


def test_insufficient_history_returns_flat_zero() -> None:
    bars = _generate_synthetic_bars(150)
    payload = {
        "run_id": "22222222-2222-2222-2222-222222222222",
        "symbol": "TLT",
        "as_of": "2024-08-01T22:00:00.0000000Z",
        "bars": bars,
    }
    res = build_quant_signal(payload)
    assert res["action"] == "FLAT"
    assert res["score"] == 0.0


def test_cli_single_and_batch_modes_match() -> None:
    bars = _generate_synthetic_bars(245)
    target_date = bars[230]["date"]
    single_payload = {
        "run_id": "33333333-3333-3333-3333-333333333333",
        "symbol": "GLD",
        "as_of": f"{target_date}T22:00:00.0000000Z",
        "bars": bars[:231],
    }
    batch_payload = {
        "symbol": "GLD",
        "bars": bars,
        "requests": [
            {
                "run_id": "33333333-3333-3333-3333-333333333333",
                "date": target_date,
                "as_of": f"{target_date}T22:00:00.0000000Z",
            }
        ],
    }
    cli_path = SERVICE_DIR / "cli.py"
    r_single = subprocess.run(
        [sys.executable, str(cli_path)],
        input=json.dumps(single_payload),
        text=True,
        capture_output=True,
        check=True,
    )
    r_batch = subprocess.run(
        [sys.executable, str(cli_path), "--batch"],
        input=json.dumps(batch_payload),
        text=True,
        capture_output=True,
        check=True,
    )
    single_out = json.loads(r_single.stdout)
    batch_out = json.loads(r_batch.stdout)
    assert len(batch_out) == 1
    assert batch_out[0] == single_out
    assert build_batch_signals(batch_payload) == batch_out
