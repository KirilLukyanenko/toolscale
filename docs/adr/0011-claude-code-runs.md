# ADR-0011: Runs through Claude Code on a subscription, next to API runs

Status: accepted (2026-12-07)

## Context
The owner approved Opus runs on their Claude subscription through Claude Code, not paid API calls. The variants are
built on Microsoft Agent Framework and call the Messages API, so they need a second host to run that way.

## Decision
- `toolscale mcp --variant <v>` serves one variant's tools (the same `AIFunction`s, `submit_answer` included) as a
  stdio MCP server, through the same read-only gateway. It writes the submitted answer and every GitHub call to a log
  file after each tool call.
- `toolscale eval-cc` starts `claude -p` once per task and trial. It uses:
  - `--system-prompt` with the variant's own prompt;
  - `--restricted --tools ""` (no built-in tools);
  - `--strict-mcp-config` with only that server and `--max-turns 25`;
  - `ENABLE_TOOL_SEARCH=false`, so Claude Code does not defer MCP tools behind its own search.

  `ANTHROPIC_API_KEY` and `ANTHROPIC_AUTH_TOKEN` are removed from the child's environment, so usage goes to the
  subscription. The same scorer grades the answer from the log.
- Supported: 0, 1, 2a, 4 as they are, and 2b and 3 as Claude Code counterparts (added 2026-12-08):
  - **2b → `2b-cc-tool-search@cc`.** The API's server-side tool search is not reachable from Claude Code. The
    counterpart serves all 669 operations and turns on Claude Code's own tool search (`ENABLE_TOOL_SEARCH=true`,
    `--tools ToolSearch`): Claude Code defers the MCP definitions and the model loads what it finds. Same idea, a
    different search, so the row says whose search it is.
  - **3 → `3-router@cc`.** The router runs in `claude -p` with the same `ask_<domain>` tools and prompt. Each call
    starts a nested `claude -p` with the specialist's prompt and an MCP server that has only that domain's operations
    (`toolscale mcp --domain <d>`), with at most 15 turns. Its GitHub calls and usage are folded into the router's
    log, so steps, tokens and cost include the specialists. This keeps our design; only the model host changes.
- Not done: relaying the Messages API through the subscription's sign-in, for example a server that exposes an API
  backed by it. Anthropic's terms reserve subscription sign-in for ordinary use of Claude Code and its own apps, and
  products built on the SDK use API keys ([Legal and compliance](https://code.claude.com/docs/en/legal-and-compliance)).
  `eval-cc` runs the unmodified Claude Code binary instead.
- Results are labelled `<variant>@cc` and reported in their own rows, never merged with API rows. The cost column is
  the API-equivalent price of the reported tokens. The subscription pays, and `evals/budget.md` says so.

## Consequences
- The loop is Claude Code's, not ours. Steps are `num_turns`, and usage arrives as one total per run, not per request.
  Claude Code decides prompt caching. Latency includes starting Claude Code and the MCP server (about 3 s).
- Smoke runs on public repositories, 2026-12-07, Opus 5.5, effort low:
  - 2a: 3 turns, 10 s, correct.
  - 4 (Docker sandbox): 3 turns, 9 s, correct.
  - 0: 3 turns, about 725K input tokens. The same total with Claude Code's tool search at its default and off, so
    all 669 tool definitions stay in context either way. The flag is pinned anyway.
- Probe of the counterparts, 2026-12-08 (run `probe-cc-2b3`, tasks c16, l13, m04, Opus 5.5 at medium effort):
  - Both solved 3 of 3.
  - Claude Code's tool search needs its `ToolSearch` tool allowed. With `--tools ""` it stays off even when the flag
    is on, and all 669 definitions are loaded (724K input on one question).
  - 2b: 83K input and $0.12 per run, 4× our own search (2a) and 1.6× cheaper than variant 0.
  - 3: 100K input and $0.074 per run, 17 s median.
  - A nested `claude -p` needs its own closed stdin. Inside the MCP server, the inherited stdin is the protocol pipe;
    the first probe hung there until the 8-minute timeout.
- Full run of the counterparts, 2026-12-08 to 2026-12-09 (760 runs in `full-cc-opus`, about $73 API-equivalent):
  2b 100% (380 of 380, $0.12 a run), 3 99.7% ($0.070 a run, p95 39 s).
  - Started as `dotnet toolscale.dll`, the CLI first wrote the MCP command as `dotnet mcp ...`. The server never
    started and Claude Code ran with no tools (1 turn, no answer). The four runs it produced were dropped; the command
    now keeps the dll.
