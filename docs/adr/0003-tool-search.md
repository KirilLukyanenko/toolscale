# ADR-0003: Two tool-search variants: our BM25 meta-tools and Anthropic's native tool search

Status: accepted (2026-12-07)

## Context
"Load definitions on demand" can be done by the application or by the API. Anthropic's tool search
(`tool_search_tool_bm25_20251119` / `_regex_`) accepts up to 10,000 deferred tools, returns 5 tool references per
search by default and expands them into full definitions inside the request. Every deferred definition is still
sent with every request (it is not billed as context until loaded). A custom search may return `tool_reference`
blocks too.

## Decision
- **2a, client-side (portable).** Three tools: `search_operations(query, limit)` (our BM25 over id, summary, path,
  parameter names and description start; returns one-line signatures), `describe_operation(operation_id)` (full
  parameters and response fields), `call_operation(operation_id, arguments)`. Works with any model and framework,
  and the LangGraph twin copies it.
- **2b, native.** All 669 GET operations sent as tools with `defer_loading: true`, plus `submit_answer`
  (not deferred) and `tool_search_tool_bm25`. The model calls operations directly once found.
- Both use the same response shaper and gateway.

## Consequences
- 2a vs 2b separates "is search the right idea" from "whose search is better".
- 2a costs one extra step per operation (describe) unless the search result is enough; 2b's loaded definitions are
  appended to the context and stay there.
- A later 2c may return `tool_reference` blocks from our own index to the native loader, to test search quality
  and loading mechanism independently.
