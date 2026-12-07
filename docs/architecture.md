# toolscale: architecture

**Question.** An agent has to work with an API that has more than a thousand operations, and it gets lost.
What do you do?

There are four well-known answers. Each has a famous advocate and a blog post with a big number. This project does
not pick one. It builds all four on the same model, the same tasks, the same GitHub data and the same HTTP gateway,
then measures them.

| # | Variant | What the model sees | Who chooses the operation |
|---|---|---|---|
| 0 | All tools (baseline) | all 669 GET operations as tools (~160K tokens of definitions) | the model, from everything |
| 1 | Curated tools | ~30 hand-written, task-level tools | the engineer, at design time |
| 2a | Tool search, client-side | `search_operations`, `describe_operation`, `call_operation` | the model, through our BM25 index |
| 2b | Tool search, Anthropic native | 669 tools with `defer_loading`, plus `tool_search_tool_bm25` | the model, through the API's search |
| 3 | Router + domain subagents | a router with 8 subagents as tools; each subagent has only its domain's operations | a router model, then a domain model |
| 4 | Code mode | `search_sdk` and `run_script`; the model writes TypeScript against a typed SDK | the model, in code |

The API is GitHub REST: the official OpenAPI description has **1,288 operations, 669 of them GET**, in 46 tags
(counted on 2026-12-07 from the pinned file in `data/github-openapi/`). Only GET is used (ADR-0006).

## What is measured

Every task runs **5 times per variant**. The README table reports, per variant:

| Metric | Definition |
|---|---|
| Task success | Share of runs whose answer matches the ground truth exactly (sets: F1 = 1; values: equal after normalisation). |
| F1 | For set answers, mean F1 against the expected set. Partial credit, reported next to success. |
| pass^k | Chance that all k runs of a task succeed, averaged over tasks: `C(c,k)/C(n,k)` (τ-bench). Reported for k = 1 and 5. |
| Tool-selection accuracy | Recall of the operations a correct solution needs (`required_operations` in the task) among the operations the run actually called, and precision of the calls made. |
| Steps | Model requests per run (each round trip to the Messages API counts, subagents included). |
| Tokens | Input, cache write, cache read and output tokens, summed over the run. |
| Latency | Wall-clock time of the run, end to end. |
| Cost | Tokens times the price table in `evals/prices.json`, in USD per run and per successful run. |

Tool-selection accuracy is measured at the gateway, not from the transcript, so code mode (where the model never
emits a tool call per operation) is scored the same way as the others.

## Components

```text
            ┌───────────────────────── Toolscale.Evals ─────────────────────────┐
 tasks ───▶ │ runner: variant × task × trial → RunRecord → scorer → report/budget │
            └──────────────┬──────────────────────────────────────────────────────┘
                           │ IAgentVariant.RunAsync(task)
        ┌──────────────────┼───────────────────────────────────────────────┐
        │ Toolscale.Agents │                                               │
        │  0 all tools     1 curated     2a search    3 router+subagents     │  Microsoft Agent Framework
        │  ChatClientAgent over the Anthropic IChatClient, metered        │  (Microsoft.Agents.AI 1.28)
        │                                                                   │
        │  2b native tool search: defer_loading tools + tool_search_tool    │  Anthropic C# SDK 13.17
        │     passed through the same IChatClient                           │
        │  4  code mode: run_script → Docker (Deno, --network none) ⇄ RPC  │
        └──────────────────┬───────────────────────────────────────────────┘
                           │ every GitHub call
            ┌──────────────▼──────────────┐
            │ Toolscale.Core              │  OperationCatalog (OpenAPI → 1,288 ops)
            │ IGitHubGateway: GET only,   │  BM25 index, tool schemas, ResponseShaper
            │ fixture owners only, cache  │  CallLog (what each run called)
            └──────────────┬──────────────┘
                           ▼
                 api.github.com (fixture organization, read-only token)
```

- **Toolscale.Core**: loads the OpenAPI file into `ApiOperation` records, builds tool schemas and the BM25 index,
  and owns the only path to GitHub (`IGitHubGateway`). The gateway expands path templates itself, rejects anything
  but GET, rejects owners outside the fixture, and logs every call.
- **Toolscale.Agents**: one class per variant behind `IAgentVariant`. Every variant ends by calling the same
  `submit_answer` tool, so answers are structured and graded the same way.
- **Toolscale.Evals**: task files, fixture spec, scorer, runner, budget log and report generator.
- **Toolscale.Cli**: `toolscale catalog | search | seed | verify-fixture | eval | report`.
- **python/langgraph-twin**: variant 2a rebuilt in LangGraph, for the framework comparison (ADR-0010).

## Fixture and ground truth

Tasks run against a dedicated GitHub organization that is created from a declarative spec
(`fixtures/fixture.yaml`): repositories, deterministic git history (fixed author dates, so commit SHAs are stable),
labels, milestones, issues, pull requests, releases, topics, Actions variables and environments, rulesets, teams.
Every expected answer is computed from that spec, not by asking the API, and `toolscale verify-fixture` checks the
live organization against the spec before a paid run. Details in ADR-0008.

## Cost control

Paid runs start only with the owner's yes. `toolscale eval` prints an estimate first, stops at `--max-usd`, and
appends every run (model, variants, tasks, trials, tokens, cost) to `evals/budget.md`. Raw results go to
`evals/runs/<run-id>/`. GitHub responses are cached per URL during a run: the fixture does not change, so repeated
reads cost neither rate limit nor time, and the cache is part of the run record.

## Decisions

| ADR | Decision |
|---|---|
| [0001](adr/0001-measure-not-pick.md) | Measure all approaches on one harness instead of picking one |
| [0002](adr/0002-agent-framework-and-raw-api.md) | Microsoft Agent Framework for every variant; provider features pass through the Anthropic `IChatClient` |
| [0003](adr/0003-tool-search.md) | Two tool-search variants: our BM25 meta-tools and Anthropic's native tool search |
| [0004](adr/0004-router-and-domains.md) | Router with eight domain subagents, domains from OpenAPI tags |
| [0005](adr/0005-code-mode-sandbox.md) | Code mode: TypeScript in a Docker sandbox with no network; API calls over RPC to the host |
| [0006](adr/0006-read-only.md) | Read-only by construction |
| [0007](adr/0007-response-shaping.md) | One response shaper for every variant |
| [0008](adr/0008-evaluation.md) | Fixture organization, deterministic ground truth, metrics, trials |
| [0009](adr/0009-model-and-budget.md) | One model for all variants, chosen by the owner; budget log and hard cap |
| [0010](adr/0010-langgraph-twin.md) | A LangGraph twin of variant 2a |
| [0011](adr/0011-claude-code-runs.md) | Runs through Claude Code on a subscription, next to API runs |

## Sources (read 2026-12-07)

- Anthropic, tool search tool docs: <https://platform.claude.com/docs/en/agents-and-tools/tool-use/tool-search-tool>
  — up to 10,000 deferred tools, 5 results per search by default, custom search may return `tool_reference` blocks.
- Anthropic engineering, "Introducing advanced tool use" (2025-11-24):
  <https://www.anthropic.com/engineering/advanced-tool-use> — tool search cut ~77K tokens of definitions to ~8.7K and
  raised MCP-eval accuracy (Opus 4: 49% → 74%).
- Anthropic engineering, "Code execution with MCP" (2025-11-04):
  <https://www.anthropic.com/engineering/code-execution-with-mcp> — present tools as code; one workflow went from
  150K to 2K tokens.
- Cloudflare, "Code Mode: the better way to use MCP" (2025-09-26): <https://blog.cloudflare.com/code-mode/> and
  "Code Mode: give agents an entire API in 1,000 tokens" (2026-02-20): <https://blog.cloudflare.com/code-mode-mcp/>
  — TypeScript generated from schemas, run in an isolate with no network; the supervisor holds the keys.
- Microsoft Agent Framework 1.0 GA (2026-04-03):
  <https://devblogs.microsoft.com/agent-framework/microsoft-agent-framework-version-1-0/>; Anthropic provider:
  <https://learn.microsoft.com/en-us/agent-framework/agents/providers/anthropic>; NuGet `Microsoft.Agents.AI` 1.28.0
  (2026-11-06).
- Anthropic C# SDK (`Anthropic` 13.17.0, 2026-12-03), `AsIChatClient`:
  <https://platform.claude.com/docs/en/cli-sdks-libraries/sdks/csharp>
- GitHub REST API description: <https://github.com/github/rest-api-description>; rate limits:
  <https://docs.github.com/en/rest/using-the-rest-api/rate-limits-for-the-rest-api>
- LangGraph interrupts: <https://docs.langchain.com/oss/python/langgraph/interrupts>
- τ-bench and pass^k (Yao et al., 2024): <https://arxiv.org/abs/2406.12045>
- Related benchmarks on large tool spaces: RAG-MCP <https://arxiv.org/abs/2505.03275>, MCP-Bench
  <https://arxiv.org/abs/2508.20453>, LiveMCPBench <https://arxiv.org/abs/2508.01780>, "How Many Tools Should an LLM
  Agent See?" <https://arxiv.org/abs/2605.24660>
