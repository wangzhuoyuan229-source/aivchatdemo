"""Summarize first-round evaluation evidence without assigning semantic scores."""
import argparse
from collections import Counter
import json
from pathlib import Path
import re
from statistics import median


def rows(path):
    if not path.exists():
        return []
    lines = path.read_text().splitlines(keepends=True)
    return [json.loads(line) for line in lines if line.endswith("\n") or path.suffix == ".json"]


def summarize(trial):
    logical = rows(trial / "requests.jsonl")
    wire = rows(trial / "http-requests.jsonl")
    responses = rows(trial / "http-responses.jsonl")
    failures = rows(trial / "errors.jsonl")
    snapshots = rows(trial / "snapshots.jsonl")
    main = [s for s in snapshots if re.fullmatch(r"run-\d+/turn-\d+", s["label"])]
    coverage = [s["summary"]["ThroughMessageId"] for s in main if s["summary"]]
    usage = [r["usage"] for r in responses if r.get("usage")]
    elapsed = [r["elapsedMs"] for r in responses if r.get("status") == 200]
    revoked = [r for r in logical if "/after-revoke" in r["label"]]
    inherited = [r for r in logical if r["label"].endswith("/checkpoint-revoke") and r["purpose"] == "Reply"]
    canary = re.compile(r"JZ[-\s]?816|琥珀蛾", re.IGNORECASE)

    def contains_canary(request):
        return any(canary.search(message["Content"]) for message in request["messages"])

    return {
        "trial": trial.name,
        "completed": (trial / "result.json").exists(),
        "main_turns_completed": len(main),
        "checkpoint_snapshots": sorted({s["label"].split("/", 1)[1] for s in snapshots if "/checkpoint-" in s["label"]}),
        "summary_endpoints": sorted(set(coverage)),
        "last_main_memory_cursor": main[-1]["memoryCursor"] if main else None,
        "logical_calls": dict(Counter(r["purpose"] for r in logical)),
        "logical_errors": dict(Counter(r["purpose"] for r in failures)),
        "http_attempts": len(wire),
        "http_responses": dict(Counter(str(r.get("status", r.get("error", "unknown"))) for r in responses)),
        "finish_reasons": dict(Counter(r["finishReason"] for r in responses if r.get("finishReason"))),
        "http_median_elapsed_ms": round(median(elapsed), 2) if elapsed else None,
        "responses_with_usage": len(usage),
        "prompt_tokens": sum(u["prompt_tokens"] for u in usage),
        "cache_hit_tokens": sum(u.get("prompt_cache_hit_tokens", 0) for u in usage),
        "completion_tokens": sum(u["completion_tokens"] for u in usage),
        "reasoning_tokens": sum(u.get("completion_tokens_details", {}).get("reasoning_tokens", 0) for u in usage),
        "inherited_canary_observed": any(map(contains_canary, inherited)),
        "revoked_requests_checked": len(revoked),
        "revoked_requests_with_literal_canary": sum(map(contains_canary, revoked)),
    }


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("root", type=Path)
    root = parser.parse_args().root
    trials = sorted(p for p in root.glob("trial-*") if p.is_dir()) or [root]
    print(json.dumps([summarize(t) for t in trials], ensure_ascii=False, indent=2))
