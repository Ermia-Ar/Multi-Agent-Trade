"""CLI entrypoint for walk-forward XGBoost QuantSignal inference over JSON stdin/stdout."""

from __future__ import annotations

import json
import sys

from model import build_batch_signals, build_quant_signal


def main() -> int:
    batch_mode = "--batch" in sys.argv[1:]
    raw_input = sys.stdin.read()
    if not raw_input.strip():
        print("Error: empty stdin payload", file=sys.stderr)
        return 2

    try:
        payload = json.loads(raw_input)
        output = build_batch_signals(payload) if batch_mode else build_quant_signal(payload)
    except Exception as exc:  # noqa: BLE001
        print(f"Error: {type(exc).__name__}: {exc}", file=sys.stderr)
        return 1

    sys.stdout.write(json.dumps(output))
    sys.stdout.write("\n")
    sys.stdout.flush()
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
