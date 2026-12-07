# ADR-0005: Code mode: TypeScript in a Docker sandbox with no network; API calls over RPC to the host

Status: accepted (2026-12-07)

## Context
Cloudflare's Code Mode and Anthropic's "code execution with MCP" argue that models write code against an API better
than they emit long chains of tool calls, and that intermediate data should stay out of the context. Running model
code needs a sandbox. The brief asked for "a Docker sandbox with network limited to api.github.com".

## Decision
- The model gets two tools: `search_sdk(query)` returns TypeScript signatures (with doc comments) of matching SDK
  methods from the same BM25 index as variant 2a; `run_script(code)` runs a TypeScript script and returns its
  console output (capped).
- The SDK (`gh.<tag>.<method>(params)`) is generated from the OpenAPI catalog: one typed method per GET operation.
  Inside the sandbox every method sends `{operationId, arguments}` as a JSON line to stdout and reads the result
  from stdin; the host answers through the same `IGitHubGateway` as every other variant.
- The container runs Deno with `--network none` (stricter than "only api.github.com"), a read-only root filesystem,
  a non-root user, memory, CPU and pids limits, and a wall-clock timeout. Deno itself runs with no permissions
  except reading the SDK file.
- The GitHub token never enters the sandbox; the host enforces GET-only and the fixture allowlist.

## Consequences
- Tool-selection accuracy is measured for code mode exactly as for the others: the gateway logs the operations the
  script called.
- A per-run container start costs latency (measured and reported). Containers are not reused between runs.
- Alternatives considered: Anthropic's hosted code execution with programmatic tool calling (no sandbox to run, but
  the scripts run on Anthropic's side and the calls still come back to us; a possible variant 4b), and C# scripting
  with Roslyn (slower start, less common in training data).
