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
- Supported: 0, 1, 2a, 4. Not supported:
  - 2b needs the API's server-side tool search.
  - 3's tools call a model themselves (domain subagents through the API). A Claude Code version of 3 would use
    Claude Code subagents, which is a different design and would be measured as its own variant.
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
