# ADR-0004: Router with eight domain subagents, domains from OpenAPI tags

Status: accepted (2026-12-07)

## Context
Splitting a big tool space between specialised agents is the multi-agent answer. GitHub's 46 OpenAPI tags are a
ready-made split, but tags are uneven (repos 204 operations, pulls 36), and `repos` mixes releases, deployments and
code.

## Decision
- Eight domains (`Domains.cs`): code, issues, pulls, actions, org, security, releases, platform. Tags map to domains;
  the `x-github.category` field moves releases and deployments out of `repos`. GET operations per domain:
  platform 158, org 144, actions 111, code 96, security 62, issues 49, releases 28, pulls 21.
- The router agent gets eight tools, one per domain subagent (`ask_<domain>(question)`), with the domain
  description. A subagent gets only its domain's GET operations as direct tools and answers in text. The router may
  call several subagents and combines their answers, then calls `submit_answer`.
- Subagents run with fresh context per call; the router never sees raw API responses.

## Consequences
- Measures routing errors separately: a run that asks the wrong domain is visible in the log.
- Large domains (100+ tools) bring back the original problem inside the subagent. That is a finding to report, not
  a bug to hide; a follow-up variant can put tool search inside large domains.
- More model requests per task (router plus at least one subagent) and more latency; the table shows by how much.
