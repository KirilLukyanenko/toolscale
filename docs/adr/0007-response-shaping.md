# ADR-0007: One response shaper for every variant

Status: accepted (2026-12-07)

## Context
GitHub responses are verbose: every object carries a dozen hypermedia URLs and full user objects. Token counts per
variant would mostly measure JSON noise unless all variants get the same treatment.

## Decision
- `ResponseShaper` drops `url`, `*_url`, `node_id` and `_links`, flattens user objects to their login, and caps the
  text at 16,000 characters with a hint to page or narrow the query. Pagination hints come from the `Link` header.
- Every variant whose API results reach the model uses it. In code mode the script receives the full JSON (it never
  reaches the model unless printed), and only the printed output is capped.

## Consequences
- Token numbers compare the approaches, not the payload format.
- Shaping can hide a field a task needs; the fixture tasks are checked against shaped responses.
