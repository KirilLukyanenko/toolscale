# ADR-0010: A LangGraph twin of variant 2a

Status: accepted (2026-12-07)

## Decision
- `python/langgraph-twin` rebuilds variant 2a (search, describe, call, submit) in LangGraph (1.2.x) with
  `langchain-anthropic`, a SQLite checkpointer and a thread id per run.
- It adds one write tool (`comment_on_issue`) guarded by `interrupt()` before the call, resumed with
  `Command(resume=...)`; in evals the write is always declined, so the twin stays read-only.
- It calls the same GitHub fixture through its own small gateway with the same rules, runs the same task files,
  and writes the same JSON lines, so the runner scores it like any variant.
- It runs in Docker (no local Python needed).

## Consequences
- The README compares the two frameworks on the same agent: code size, how state, checkpoints and human approval
  are expressed, and the measured numbers.
