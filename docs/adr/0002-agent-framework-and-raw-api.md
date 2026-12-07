# ADR-0002: Microsoft Agent Framework where it fits; the raw Messages API where a provider feature needs it

Status: accepted (2026-12-07)

## Context
Microsoft Agent Framework (MAF) went GA on 2026-04-03 and is the successor of Semantic Kernel and AutoGen. Its
.NET packages (`Microsoft.Agents.AI` 1.28.0, `.Anthropic`, `.Workflows`) sit on Microsoft.Extensions.AI
(`IChatClient`, `AIFunction`). The official Anthropic C# SDK (13.17.0) ships `AsIChatClient`, and MAF's Anthropic
provider wraps it (`AsAIAgent`). The provider's feature table covers function tools, approvals and MCP; it does not
cover Anthropic server tools such as tool search, or `defer_loading`.

## Decision
- Variants 0, 1, 2a, 3 and 4 run on MAF `ChatClientAgent` over the Anthropic `IChatClient`. Our tools are
  `AIFunction`s. Subagents in variant 3 are agents exposed as functions to the router.
- Variant 2b (native tool search) calls the Messages API through the Anthropic SDK directly, in a hand-written loop,
  because `defer_loading`, `tool_search_tool_bm25` and the `server_tool_use` / `tool_search_tool_result` blocks
  must round-trip unchanged and `IChatClient` has no shape for them.
- A metering `DelegatingChatClient` sits under every MAF agent and records each model request: tokens (including
  cache reads and writes), latency, tool calls. Variant 2b records the same fields from the SDK response.
- Model parameters (model id, effort, prompt caching) are set once in configuration and applied the same way on
  both paths.

## Consequences
- The README can compare "framework" and "raw API" code for the same agent loop, which is part of the point.
- If MAF or the SDK adds first-class tool-search support, variant 2b can move to MAF and this ADR changes.
- Two loops to maintain; both are small and share the gateway, prompt and scoring.
