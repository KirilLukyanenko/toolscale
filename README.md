# toolscale

**An agent over the GitHub REST API (1,288 operations): which way of giving it the tools actually works?**

Five ways to let a Claude agent use an API far too big for its context, built on the same harness and measured on
the same 50+ read-only tasks, five trials each:

| # | Variant | Idea |
|---|---|---|
| 0 | All tools | every GET operation (669) as a tool: the baseline everyone warns about |
| 1 | Curated tools | ~30 hand-written task-level tools |
| 2a | Tool search (ours) | `search_operations` / `describe_operation` / `call_operation` over a BM25 index |
| 2b | Tool search (Anthropic) | `defer_loading` on all 669 tools + the API's BM25 tool search |
| 3 | Router + subagents | a router and eight domain subagents, each with only its domain's operations |
| 4 | Code mode | the model searches a typed TypeScript SDK and writes a script; it runs in a network-less Docker sandbox |

C# on .NET 10, [Microsoft Agent Framework](https://learn.microsoft.com/en-us/agent-framework/) over the official
Anthropic C# SDK (`IChatClient`), plus a LangGraph twin of one variant for comparison.

## Results

**Full matrix, 2026-12-07 to 2026-12-09.** All 76 tasks (48 common, 17 long-tail, 11 multi-domain), five trials each,
six variants, 2,280 runs. Claude Opus 5.5 at effort medium. The runs went through Claude Code on a subscription
([ADR-0011](docs/adr/0011-claude-code-runs.md)), so `@cc` rows run in Claude Code's loop. 2b and 3 are their Claude Code
counterparts: `2b-cc-tool-search@cc` uses Claude Code's own tool search instead of the API's, and `3-router@cc` runs each
specialist as a nested `claude -p`. `$` is what the reported tokens would cost at API prices
([`evals/prices.json`](evals/prices.json)): about $175 for the whole matrix, paid by the subscription. pass^5 is the
share of tasks solved in all five trials.

What it shows:
- **Opus did not get lost among 669 tools.** Variant 0 solved 99.7% of runs, as many as tool search. The cost is
  input: about 786K tokens a run against 12–97K for the others, so $0.19 a run, 7–8× variants 2a and 4. Even that
  price depends on the prompt cache: 99% of those tokens are cache reads, and uncached the same runs would cost
  about $3.15 each.
- **The curated set fails exactly on the long tail.** Its 33 tools cover common work (100%), but it solved only 2 of
  the 17 long-tail tasks (team repositories, Actions permissions, autolinks, vulnerability settings and so on) and
  failed the one multi-domain task (m04) that needs a team's repositories. It answered "cannot be determined" every time and never
  guessed.
- **Every way of narrowing the tools works; they differ in price.** 2a, 2b, 3 and 4 all solved 99–100% of runs and all
  17 long-tail tasks. Claude Code's own tool search (2b) missed nothing in 380 runs, but at $0.12 a run it costs 4.6×
  our search (2a): each search is one more turn and loads the definitions it finds, about 82K input tokens a run
  against 13K. The router (3) costs $0.070 and takes twice as long (p50 17 s, p95 39 s), because each specialist is a second
  conversation; its one miss (c15) was a specialist that came back with no data.
- **Tool search (2a) and code mode (4) solved everything at the lowest cost.** Code mode is the cheapest per run
  ($0.023): intermediate data stays in the sandbox. Its few misses are format, not knowledge: once it ended without
  calling `submit_answer`, and on c31 ("workflows in atlas-api and atlas-web") variants 1, 2a and 4 each once grouped
  the names by repository instead of returning one list. The wording invites that; the scorer stays strict.
- **What decides between them is the cost and the long tail, not accuracy on common work.** On common tasks all six
  are at 99–100%.

The 10-task pilot that came first ([`evals/runs/pilot-cc-opus/`](evals/runs/pilot-cc-opus/)) showed the same picture.
Every miss with the scorer's reason is in [`failures.md`](evals/runs/full-cc-opus/failures.md). Every run that used a model is
in [`evals/budget.md`](evals/budget.md); raw runs are in
[`evals/runs/full-cc-opus/`](evals/runs/full-cc-opus/).

<!-- results:start -->
<picture>
  <source media="(prefers-color-scheme: dark)" srcset="docs/img/results-dark.svg">
  <img alt="Long-tail tasks solved and cost per run, by variant (the same numbers are in the table below)" src="docs/img/results-light.svg">
</picture>

**claude-opus-5-5**, 76 tasks, run `full-cc-opus`

| Variant | Success | pass^5 | F1 | Success common | Success long-tail | Success multi-domain | Tool recall | Tool precision | Steps | Input tok | Cache read | Output tok | p50 s | p95 s | $/run | $/success |
|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|
| 0-all-tools@cc | 100% | 99% | 1.00 | 100% | 99% | 100% | 100% | 94% | 3.5 | 786,133 | 99% | 437 | 8.8 | 14.2 | 0.1906 | 0.1911 |
| 1-curated@cc | 79% | 78% | 0.79 | 100% | 12% | 91% | 77% | 79% | 3.5 | 28,886 | 91% | 487 | 9.1 | 15.2 | 0.0292 | 0.0371 |
| 2a-search@cc | 100% | 99% | 1.00 | 100% | 100% | 100% | 100% | 96% | 3.5 | 12,766 | 79% | 469 | 8.8 | 14.9 | 0.0265 | 0.0266 |
| 2b-cc-tool-search@cc | 100% | 100% | 1.00 | 100% | 100% | 100% | 100% | 95% | 4.5 | 82,256 | 76% | 590 | 10.3 | 15.7 | 0.1218 | 0.1218 |
| 3-router@cc | 100% | 99% | 1.00 | 100% | 100% | 100% | 97% | 87% | 6.4 | 96,506 | 93% | 1,000 | 16.6 | 39.2 | 0.0699 | 0.0700 |
| 4-code-mode@cc | 99% | 97% | 0.99 | 99% | 100% | 100% | 100% | 95% | 3.8 | 11,874 | 84% | 524 | 10.2 | 15.8 | 0.0226 | 0.0227 |

Source: `evals/runs/full-cc-opus`.
<!-- results:end -->

## LangGraph twin: the same agent in two frameworks

Variant 2a also exists in Python on LangGraph ([`python/langgraph-twin`](python/langgraph-twin)), with a graph, a
SQLite checkpointer and human approval (`interrupt()`) before its one write tool. Both run the same prompt, operation
texts, tasks, gateway rules and scorer, so the difference is the framework.

| | Microsoft Agent Framework (C#) | LangGraph (Python) |
|---|---|---|
| Agent loop | `ChatClientAgent` over `IChatClient`; `FunctionInvokingChatClient` runs tools until no tool calls remain | an explicit `StateGraph`: agent node, conditional edges on tool calls, tool and approval nodes |
| Ending on an answer | `submit_answer` sets `FunctionInvokingChatClient.CurrentContext.Terminate` | routing to a `submit` node, then `END` |
| Step cap | `MaximumIterationsPerRequest` | `recursion_limit` (counts graph steps, not model calls) |
| State and resume | an `AgentSession` per conversation; you persist it yourself (`SerializeSession`) and restore it later | checkpointer per step under a thread id; resume in another process |
| Human approval | wrap the tool in `ApprovalRequiredAIFunction`; the run returns a `ToolApprovalRequestContent` to answer on the next call (not used here: the C# variants have no write tools) | `interrupt()` in a node, `Command(resume=...)` to continue |
| Provider features (deferred tools, server tool search, caching) | pass through the Anthropic `IChatClient` (`AdditionalProperties`, `AsAITool()`, `RawRepresentationFactory`) | `langchain-anthropic` parameters (`cache_control`, `output_config`) |
| Metering | a `DelegatingChatClient` around the model | read `usage_metadata` on each `AIMessage` |
| Code for this agent | ~70 lines in the variant + ~220 shared (agent base, metering, tools) | ~170 lines (graph and tools) |

The C# variant 2a is in the pilot above; the twin runs on the API (`langchain-anthropic`), so its numbers wait for an API run.


## Status

- [x] Architecture and decisions: [`docs/architecture.md`](docs/architecture.md), [`docs/adr/`](docs/adr/)
- [x] OpenAPI catalog (1,288 operations), BM25 operation search, read-only GitHub gateway, response shaper
- [x] Variants 0–3 on Microsoft Agent Framework (2b uses Anthropic native tool search through the same `IChatClient`)
- [x] 76 tasks (48 common, 17 long-tail, 11 multi-domain) with ground truth computed from [`fixtures/fixture.yaml`](fixtures/fixture.yaml)
- [x] Eval runner, scorer, offline cost estimate, budget log, README table generator
- [x] Fixture seeder and verifier with deterministic commit ids ([`docs/fixture.md`](docs/fixture.md))
- [x] Fixture organization [toolscale-fixtures](https://github.com/toolscale-fixtures) seeded and verified (commit SHAs included)
- [x] Pilot: 10 tasks × 1 trial, variants 0, 1, 2a, 4 on Opus through Claude Code
- [x] Full matrix: 76 tasks × 5 trials, variants 0, 1, 2a, 4 on Opus through Claude Code (1,520 runs)
- [x] Claude Code counterparts of 2b (Claude Code's own tool search) and 3 (router with nested `claude -p` specialists): probe on 3 tasks, 3/3 each
- [x] Full matrix for 2b and 3 through Claude Code (760 runs, 2026-12-09)
- [ ] The API versions of 2b and 3 and the LangGraph twin (need API runs)
- [x] Variant 4, code mode: typed TypeScript SDK, Deno in a locked-down Docker container, RPC to the host gateway
- [x] LangGraph twin of variant 2a (graph, SQLite checkpointer, `interrupt()` before writes), scored by the same harness
- [x] Claude Code path: variants 0, 1, 2a, 4 as an MCP server driven by `claude -p` on a subscription, scored by the same harness; smoke-tested on public repositories

## Run

```powershell
dotnet test Toolscale.slnx
dotnet run --project src/Toolscale.Cli -- catalog                  # operations and tool-definition sizes per domain
dotnet run --project src/Toolscale.Cli -- search "reviews on a pull request"
dotnet run --project src/Toolscale.Cli -- tasks                    # every task with its expected answer
dotnet run --project src/Toolscale.Cli -- estimate --trials 5      # offline cost estimate, no API calls
```

A paid run (needs `ANTHROPIC_API_KEY` or `ant auth login`, and `TOOLSCALE_GITHUB_TOKEN`, a read-only token for the
fixture organization). It refuses to start without a spending cap and a recorded approval, prints the estimate first,
stops at the cap, and appends a line to [`evals/budget.md`](evals/budget.md):

```powershell
dotnet run --project src/Toolscale.Cli -- eval --variants 1,2a --tier common --trials 5 --max-usd 20 --approved 'owner, 2026-12-07, USD 20'
dotnet run --project src/Toolscale.Cli -- report <run-id> --readme
```

Runs through Claude Code on a subscription instead of the API ([ADR-0011](docs/adr/0011-claude-code-runs.md)), for
variants 0, 1, 2a and 4, and for Claude Code counterparts of 2b and 3 (`2b-cc-tool-search@cc` uses Claude Code's
tool search; `3-router@cc` runs each specialist as a nested `claude -p`). Each run is `claude -p` with only the
variant's tools, served by `toolscale mcp`; no API key is passed. Rows are labelled `@cc` and cost is the API-equivalent price of the tokens:

```powershell
dotnet run --project src/Toolscale.Cli -- eval-cc --variants 0,1,2a,4 --limit 10 --approved 'owner, 2026-12-07, Claude Code subscription'
dotnet run --project src/Toolscale.Cli -- eval-cc --variants 2a --org <owner> --ask "<question>" --approved '...'   # one unscored question on any public owner
```

Commits are scanned for secrets by gitleaks: run `git config core.hooksPath .githooks` once per clone.
