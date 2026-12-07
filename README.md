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

**Pilot, 2026-12-07.** 10 of the 76 tasks: 4 common, 4 long-tail, 2 multi-domain. One trial each, Claude Opus 5.5 at
effort medium. The runs went through Claude Code on a subscription ([ADR-0011](docs/adr/0011-claude-code-runs.md)), so
`@cc` rows run in Claude Code's loop. Variants 2b and 3 need the API and are not in it yet. `$` is what the reported
tokens would cost at API prices ([`evals/prices.json`](evals/prices.json)). Ten tasks and one trial are enough to see
the shape, not to rank close variants: the full matrix (76 tasks × 5 trials) is next.

What the pilot shows:
- **Opus did not get lost among 669 tools.** It found the right operation every time. The price is input: about
  776K tokens a run, against 9–31K for the other variants. With the prefix cached, a warm run costs about $0.16, and
  the first run of the batch $1.34 for writing the cache. That is 8–15× the cost of variants 2a and 4.
- **The curated set fails exactly on the long tail.** Its 33 tools cover common work, so all 4 long-tail tasks ended
  with "cannot be determined" (tag type, autolinks, a repository's teams, branch protection details). It did not guess.
- **Tool search (2a) and code mode (4) solved everything at the lowest cost.** Code mode used the fewest tokens: the
  intermediate data stays in the sandbox.

Every run that used a model is in [`evals/budget.md`](evals/budget.md); raw runs are in
[`evals/runs/pilot-cc-opus/`](evals/runs/pilot-cc-opus/).

<!-- results:start -->
**claude-opus-5-5**, 10 tasks, run `pilot-cc-opus`

| Variant | Success | pass^1 | F1 | Success common | Success long-tail | Success multi-domain | Tool recall | Tool precision | Steps | Input tok | Cache read | Output tok | p50 s | p95 s | $/run | $/success |
|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|
| 0-all-tools@cc | 100% | 100% | 1.00 | 100% | 100% | 100% | 100% | 100% | 3.5 | 776,398 | 96% | 441 | 8.6 | 12.0 | 0.2939 | 0.2939 |
| 1-curated@cc | 60% | 60% | 0.60 | 100% | 0% | 100% | 70% | 70% | 3.7 | 30,962 | 88% | 595 | 12.8 | 17.3 | 0.0390 | 0.0650 |
| 2a-search@cc | 100% | 100% | 1.00 | 100% | 100% | 100% | 100% | 100% | 3.5 | 13,701 | 75% | 466 | 9.3 | 12.3 | 0.0315 | 0.0315 |
| 4-code-mode@cc | 100% | 100% | 1.00 | 100% | 100% | 100% | 100% | 98% | 3.3 | 9,275 | 80% | 434 | 9.7 | 14.1 | 0.0196 | 0.0196 |

Source: `evals/runs/pilot-cc-opus`.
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
- [ ] Full matrix (76 tasks × 5 trials), variants 2b and 3 (need API runs)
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
variants 0, 1, 2a and 4. Each run is `claude -p` with only the variant's tools, served by `toolscale mcp`; no API key
is passed. Rows are labelled `@cc` and cost is the API-equivalent price of the tokens:

```powershell
dotnet run --project src/Toolscale.Cli -- eval-cc --variants 0,1,2a,4 --limit 10 --approved 'owner, 2026-12-07, Claude Code subscription'
dotnet run --project src/Toolscale.Cli -- eval-cc --variants 2a --org <owner> --ask "<question>" --approved '...'   # one unscored question on any public owner
```

Commits are scanned for secrets by gitleaks: run `git config core.hooksPath .githooks` once per clone.
