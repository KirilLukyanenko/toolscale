# ADR-0001: Measure all approaches on one harness instead of picking one

Status: accepted (2026-12-07)

## Context
"Thousands of tools, the agent gets lost" has several published answers: curate fewer tools, search tools on
demand, route to specialised subagents, or let the model write code against an SDK. Each answer comes with a number
measured on its author's own setup (Anthropic: 49% → 74% accuracy with tool search; Anthropic and Cloudflare: 98%+
fewer tokens with code). Those numbers are not comparable with each other, and none is on the API I care about.

## Decision
- Build every approach as a variant behind one interface (`IAgentVariant`), on the same model, with the same system
  prompt core, the same `submit_answer` tool, the same GitHub gateway and the same response shaper.
- Include the naive baseline (all 669 GET operations as tools) so the other variants are measured against what they
  claim to fix.
- Report quality, reliability (pass^k), tool selection, steps, tokens, latency and cost side by side, including
  where a variant fails.

## Consequences
- The answer to the interview question becomes "it depends, and here is on what", with numbers.
- Every variant must be built well enough to be a fair representative; a weak variant would make the comparison
  worthless. Each variant's known weaknesses are listed in its ADR.
- One model only; model choice is a separate experiment (ADR-0009).
