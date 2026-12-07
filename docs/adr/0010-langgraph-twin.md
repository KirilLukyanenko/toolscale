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

## Implementation notes (2026-12-07)
- LangGraph 1.2.25, langgraph-checkpoint-sqlite 3.1.3, langchain-anthropic 1.9.0 on Python 3.13 (pinned in
  `requirements.txt`). Thinking is adaptive (on by default on Opus 5.5) with `output_config.effort`; prompt caching
  uses the same top-level `cache_control` breakpoint as the C# variants.
- Parity: `toolscale export-twin` exports the operation texts, prompt and tasks; CI fails if the committed prompt or
  tasks differ from what C# would export. Search parity is tested on five queries.
- The `approve` node asks before it acts: every `interrupt()` comes first, and tools run only after the resume, since
  LangGraph re-runs the node from the start on resume.
