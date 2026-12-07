# ADR-0009: One model for all variants, chosen by the owner; budget log and hard cap

Status: proposed (2026-12-07): model and budget wait for the owner's answer

## Decision
- All variants, router and subagents included, use the same model and effort, set in `evals/config.json`. The
  default in code is Claude Opus 5.5 at effort `medium`; the owner picks the model for the headline table.
- Prompt caching is on for the stable prefix (system prompt and tool definitions) in every variant.
- Before a paid run, `toolscale eval --estimate` prints the expected cost from a pilot of a few tasks. A run stops
  when its spend passes `--max-usd`. Every run appends a line to `evals/budget.md`.
- Paid runs start only after the owner's explicit yes for that budget.

## Consequences
- A cheaper model for subagents or routing is a separate experiment, not mixed into the comparison.
