# Working on toolscale

Read `docs/architecture.md` first, then the ADR for the area you touch. A change to a decision updates its ADR in
the same commit. English for code and docs.

- Every variant reaches GitHub only through `IGitHubGateway` (GET only, fixture owners only). Never add a tool that
  writes, except the guarded one in the LangGraph twin (ADR-0006).
- All variants share the model settings, response shaper and `submit_answer`; a change to one is a change to all.
- Expected answers come from `fixtures/fixture.yaml`, never from the live API or a model.
- Eval runs call the real model and cost money: run them only with the owner's yes for that budget, and commit the
  files they write to `evals/runs/` and the line in `evals/budget.md`.
- `dotnet build Toolscale.slnx` (warnings are errors) and `dotnet test Toolscale.slnx` pass before a commit.
- No secrets, hostnames or personal paths in code or docs. The pre-commit hook runs gitleaks:
  `git config core.hooksPath .githooks` once per clone.
