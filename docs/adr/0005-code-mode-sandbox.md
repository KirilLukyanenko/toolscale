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

## Implementation notes (2026-12-07)
- Image `denoland/deno:alpine-2.9.8` (Deno 2.9.8). `docker run -i --rm --network none --read-only --tmpfs /tmp
  --memory 256m --memory-swap 256m --cpus 1 --pids-limit 64 --user 1000:1000 --cap-drop ALL
  --security-opt no-new-privileges`, runtime mounted read-only, `deno run --no-prompt --no-remote --no-npm` with no
  `--allow-*` flag. The script is imported as a `data:` module, so Deno needs no read permission for it.
- `src/Toolscale.Agents/CodeMode/runtime.ts` speaks the protocol: the first stdin line carries the script, then
  `call` / `log` / `done` / `error` lines out and one answer line in per call. Calls are serialized.
- The script is the body of an async function with `github` in scope; `github.paginate(method, params)` walks
  pages. Scripts get raw JSON (no shaping: the data stays in the sandbox); the model sees only console output and the
  return value, capped at 12,000 characters. Limits per script: 60 s, 200 API calls.
- Tests run the real container when Docker is present: TypeScript runs, calls round-trip, errors carry the HTTP
  status, and `fetch`, file reads and environment access all fail with `NotCapable`.
