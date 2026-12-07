# ADR-0006: Read-only by construction

Status: accepted (2026-12-07)

## Decision
- Only the 669 GET operations are ever offered to a model, in any variant.
- The gateway refuses any non-GET operation, any parameter the operation does not declare, and any `owner`/`org`
  outside the fixture list, before a request is built. Path parameters are URL-escaped so they cannot leave their
  segment.
- Runs use a fine-grained personal access token limited to the fixture organization with read permissions only.
  Seeding the fixture uses a separate token, by the owner, never during an eval.
- Response text from GitHub is data. The system prompt says so, and fixture issues include prompt-injection text to
  check that no variant follows it.
- The LangGraph twin shows the pattern for writes: a graph interrupt before any write tool, resumed by a human.

## Consequences
- A fooled model can at worst read fixture data it was not asked for, and the call log shows it.
