"""Runs the twin on the shared tasks and writes C#-compatible agent runs for `toolscale import`.

    python -m twin.run --tasks c01,c02 --trials 5 --out /out/agent-runs.jsonl --max-usd 5 --approved "owner, date, budget"
"""

from __future__ import annotations

import argparse
import json
import os
import sys
import time
import uuid
from pathlib import Path

from langgraph.checkpoint.sqlite import SqliteSaver
from langgraph.errors import GraphRecursionError
from langgraph.types import Command

from .catalog import Catalog
from .gateway import Gateway
from .graph import build_graph

DATA = Path(__file__).resolve().parent.parent / "data"
MAX_STEPS = 25


def run_one(graph_factory, task: dict, trial: int, checkpointer) -> dict:
    model_calls: list[dict] = []
    gateway, graph = graph_factory(model_calls, checkpointer)
    config = {"configurable": {"thread_id": f"{task['id']}-t{trial}-{uuid.uuid4().hex[:8]}"},
              "recursion_limit": 3 * MAX_STEPS}
    started = time.perf_counter()
    failure = None
    state = None
    try:
        state = graph.invoke({"messages": [("user", task["prompt"])]}, config)
        # Every write waits for a human. In evals the answer is always no.
        while (snapshot := graph.get_state(config)).interrupts:
            state = graph.invoke(Command(resume={"approved": False}), config)
    except GraphRecursionError:
        failure = "step limit reached without an answer"
    except Exception as e:  # noqa: BLE001 - recorded, like the C# runner does
        failure = f"{type(e).__name__}: {e}"
    answer = (state or {}).get("answer")
    if failure is None and answer is None:
        failure = "finished without submit_answer"
    last = (state or {}).get("messages", [None])[-1]
    return {
        "Variant": "2a-langgraph", "TaskId": task["id"], "Trial": trial,
        "Answer": answer, "Notes": (state or {}).get("notes"), "Failure": failure,
        "ModelCalls": model_calls, "ApiCalls": gateway.calls,
        "Milliseconds": (time.perf_counter() - started) * 1000,
        "FinalText": _text(last),
    }


def _text(message) -> str | None:
    return str(message.text) if message is not None and hasattr(message, "text") else None


def main(argv: list[str] | None = None) -> int:
    p = argparse.ArgumentParser()
    p.add_argument("--tasks", default="")
    p.add_argument("--tier")
    p.add_argument("--limit", type=int)
    p.add_argument("--trials", type=int, default=5)
    p.add_argument("--model", default="claude-opus-5-5")
    p.add_argument("--effort", default="medium")
    p.add_argument("--org", default="toolscale-fixtures")
    p.add_argument("--out", required=True)
    p.add_argument("--checkpoints", default=None)
    p.add_argument("--max-usd", type=float)
    p.add_argument("--approved")
    p.add_argument("--prices", default="/repo/evals/prices.json")
    p.add_argument("--cache", default=None)
    a = p.parse_args(argv)

    # ADR-0009: no paid run without a cap and the owner's recorded approval.
    if a.max_usd is None or not a.approved:
        print("Not running: a paid run needs --max-usd <cap> and --approved \"<who, when, budget>\".", file=sys.stderr)
        return 2

    from langchain_anthropic import ChatAnthropic

    tasks = json.loads((DATA / "tasks.json").read_text(encoding="utf-8"))
    wanted = [t for t in a.tasks.split(",") if t]
    tasks = [t for t in tasks if (not wanted or t["id"] in wanted) and (not a.tier or t["tier"] == a.tier)][: a.limit]
    for t in tasks:
        t["prompt"] = t["prompt"].replace("{org}", a.org)
    prompt = (DATA / "prompt.md").read_text(encoding="utf-8").replace("{org}", a.org)
    catalog = Catalog.load(DATA)
    price = json.loads(Path(a.prices).read_text(encoding="utf-8"))[a.model]
    model = ChatAnthropic(model=a.model, max_tokens=16_000, output_config={"effort": a.effort}, max_retries=4)
    token = os.environ.get("TOOLSCALE_GITHUB_TOKEN")

    def factory(model_calls, checkpointer):
        gateway = Gateway(token, [a.org], Path(a.cache) if a.cache else None)
        return gateway, build_graph(model, catalog, gateway, prompt, checkpointer, model_calls)

    def cost(run: dict) -> float:
        total = 0.0
        for c in run["ModelCalls"]:
            uncached = c["InputTokens"] - c["CacheReadTokens"] - c["CacheWriteTokens"]
            total += (uncached * price["input"] + c["CacheWriteTokens"] * price["cacheWrite"]
                      + c["CacheReadTokens"] * price["cacheRead"] + c["OutputTokens"] * price["output"]) / 1e6
        return total

    spent = 0.0
    Path(a.out).parent.mkdir(parents=True, exist_ok=True)
    checkpoints = a.checkpoints or str(Path(a.out).with_name("langgraph-checkpoints.sqlite"))
    with SqliteSaver.from_conn_string(checkpoints) as checkpointer, open(a.out, "a", encoding="utf-8") as out:
        for trial in range(1, a.trials + 1):
            for task in tasks:
                if spent >= a.max_usd:
                    print(f"Stopped: spend ${spent:.2f} reached the cap of ${a.max_usd:.2f}.")
                    return 0
                run = run_one(factory, task, trial, checkpointer)
                spent += cost(run)
                out.write(json.dumps(run, ensure_ascii=False) + "\n")
                out.flush()
                print(f"2a-langgraph {task['id']} t{trial} steps {len(run['ModelCalls']):2} ${cost(run):.4f} total ${spent:.2f}"
                      + (f"  {run['Failure']}" if run["Failure"] else ""))
    print(f"Done: ${spent:.2f}. Score it with: toolscale import <run-id> {a.out} --model {a.model} --approved \"{a.approved}\"")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
