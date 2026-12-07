# ADR-0008: Fixture organization, deterministic ground truth, metrics, trials

Status: accepted (2026-12-07)

## Decision
- **Fixture.** A dedicated GitHub organization seeded from `fixtures/fixture.yaml`: several repositories with git
  history generated locally with fixed authors and dates (stable SHAs), labels, milestones, issues and comments,
  pull requests from branches, releases and tags, topics, licence, CODEOWNERS, Actions workflows, variables and
  environments, rulesets, teams. `toolscale seed` creates it once (owner's token, owner's go); `toolscale
  verify-fixture` checks it before every paid run.
- **Tasks.** 50+ read-only tasks in `evals/tasks/*.yaml`, each with: prompt, answer type (set, number, string,
  boolean), expected answer computed from the fixture spec, the operations a correct solution needs, the domains
  involved, and a tier: `common` (covered by the curated tools), `long-tail` (not covered by them), `multi-domain`.
  Tasks name the organization explicitly; nothing depends on time.
- **Answer.** Every variant ends with `submit_answer({answer, notes})`. A run without it, over the step limit
  (25 model requests) or over the time limit is a failure.
- **Scoring.** Sets: precision, recall, F1 after normalisation (trim, case-fold, strip `#`); success = exact set.
  Numbers, strings, booleans: exact after normalisation. No LLM judge.
- **Trials.** 5 per task and variant; pass^1 and pass^5 per τ-bench (`C(c,k)/C(n,k)` averaged over tasks).
- **Tool selection.** Recall of `required_operations` among called operations (gateway log), precision of calls
  (share of calls that are in the required or an accepted-alternative set).
- **Records.** One JSON line per run in `evals/runs/<run-id>/runs.jsonl`, a summary per variant, and the README
  table generated from the summary.

## Consequences
- Results are reproducible by anyone with a token for the fixture organization; the cache of GitHub responses
  can be shared too.
- Ground truth from the spec means a seeding mistake shows up as a `verify-fixture` failure, not as a wrong score.
