# ADR-0002: Microsoft Agent Framework for every variant, over the Anthropic IChatClient

Status: accepted (2026-12-07), revised the same day after reading the SDK's IChatClient adapter

## Context
Microsoft Agent Framework (MAF) went GA on 2026-04-03 and is the successor of Semantic Kernel and AutoGen. Its
.NET packages (`Microsoft.Agents.AI` 1.28.0, `.Anthropic`, `.Workflows`) sit on Microsoft.Extensions.AI
(`IChatClient`, `AIFunction`). The official Anthropic C# SDK (13.17.0) ships `AsIChatClient`. MAF's Anthropic
provider page lists function tools, approvals and MCP, and says nothing about tool search or `defer_loading`.

The first plan was to run variant 2b (native tool search) on the raw Messages API, because those features seemed
out of reach of `IChatClient`. Reading the adapter's source showed they are not:
- `AIFunction.AdditionalProperties["DeferLoading"] = true` is copied onto the tool definition (also `Strict`,
  `InputExamples`, `AllowedCallers`, `CacheControl`);
- `ToolUnion.AsAITool()` passes any Anthropic tool through as-is, including `tool_search_tool_bm25_20251119`;
- `server_tool_use` and `tool_search_tool_result` blocks are kept as `RawRepresentation` and sent back unchanged.

## Decision
- Every variant runs on MAF `ChatClientAgent` over the Anthropic `IChatClient`, with our tools as `AIFunction`s.
  Subagents in variant 3 are agents wrapped as functions for the router.
- The pipeline is built by hand: `UseFunctionInvocation` (step cap, parallel calls) on top of a metering
  `DelegatingChatClient` that records every model request (tokens including cache reads and writes, latency,
  tool calls), and `UseProvidedChatClientAsIs` so MAF does not add a second function-invocation layer.
- Model, effort (`ChatOptions.Reasoning`), output cap and top-level prompt caching (`RawRepresentationFactory`
  returning `MessageCreateParams { CacheControl = ephemeral }`) are set in one place for all variants.
- If the first pilot run shows that the native tool-search round trip breaks through `IChatClient`, variant 2b
  moves to a hand-written Messages API loop and this ADR records why.

## Consequences
- One harness for all variants, so differences in the table come from the tool strategy, not the loop.
- The README can show how little provider-specific code the native tool search needed through the abstraction.
