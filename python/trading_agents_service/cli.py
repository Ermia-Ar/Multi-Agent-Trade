"""CLI entrypoint for TradingAgents v0.7.1 point-in-time news/macro assessment."""

from __future__ import annotations

import json
import sys

from adapter import assess, collect_env_secrets, redact_secrets


def main() -> int:
    raw = sys.stdin.read()
    if not raw.strip():
        print("Error: empty stdin payload", file=sys.stderr)
        return 2

    try:
        payload = json.loads(raw)
        result = assess(payload)
    except Exception as exc:  # noqa: BLE001
        msg = redact_secrets(f"{type(exc).__name__}: {exc}", collect_env_secrets())
        print(f"Error: {msg}", file=sys.stderr)
        return 1

    sys.stdout.write(json.dumps(result))
    sys.stdout.write("\n")
    sys.stdout.flush()
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
