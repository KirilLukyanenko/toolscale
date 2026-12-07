# The fixture organization

Every task runs against one public GitHub organization whose content is declared in
[`fixtures/fixture.yaml`](../fixtures/fixture.yaml). Expected answers are computed from that file
(`src/Toolscale.Evals/Tasks/Oracles.cs`), never from the API, so the organization must match it exactly.

## Set it up (once)

1. **Create the organization** on github.com (Free plan is enough): <https://github.com/account/organizations/new>.
   GitHub has no API for this. The default name is `toolscale-fixtures`; any other name works with `--org <name>`
   on every command, because tasks and expected answers substitute the organization.
2. **Seed it** with a short-lived classic token with scopes `repo`, `workflow` (the fixture commits workflow files)
   and `admin:org` (teams, organization variables, interaction limit):

   ```powershell
   $env:TOOLSCALE_SEED_TOKEN = '<classic token, 7-day expiry>'
   dotnet run --project src/Toolscale.Cli -- seed --dry-run   # prints every request, sends nothing
   dotnet run --project src/Toolscale.Cli -- seed
   Remove-Item Env:TOOLSCALE_SEED_TOKEN                        # then delete the token on github.com
   ```

   Seeding sends about 200 write requests, spaced a second apart as GitHub asks, so it takes a few minutes. It is
   safe to re-run: existing repositories, issues, pull requests, releases and teams are kept, settings are applied
   again, and the six-month interaction limit is renewed. Issue and pull request numbers must come out exactly as in
   the spec; if a run is interrupted half-way through a repository's issues, delete that repository and run
   `seed --repos <name>` again.
3. **Create the read-only token** the agents and the verifier use: a fine-grained token, resource owner = the
   fixture organization, all repositories, read-only:
   - Repository: Metadata, Contents, Issues, Pull requests, Actions, Variables, Environments, Administration.
   - Organization: Administration (interaction limit), Members (teams), Variables.

   ```powershell
   $env:TOOLSCALE_GITHUB_TOKEN = '<fine-grained read-only token>'
   dotnet run --project src/Toolscale.Cli -- verify-fixture
   ```

   A missing permission shows up as a 403 naming the endpoint.

## How it stays deterministic

- **Commits.** The history is built with git plumbing from the spec: author and committer are the fictional spec
  author, both dated with the spec date. The same spec gives the same commit ids on any machine, and
  `verify-fixture` rebuilds them locally and compares every branch and tag with GitHub.
- **License files.** These are GitHub's own texts from `/licenses/{key}`, with `[year]` and `[fullname]` filled in.
  GitHub then detects the license exactly as it would for any repository.
- **Milestone due dates.** These are sent at noon UTC. GitHub stores due dates in Pacific time, so a midnight-UTC
  date would come back as the previous day.
- **Reviews and comments.** Each review's comments are posted inside the review, so a pull request has exactly the
  reviews the spec lists. Reviews are `COMMENTED`: GitHub does not let the seeding account approve its own pull
  requests.
- **Nothing can change it from outside.** The interaction limit allows only collaborators to comment or open
  issues. Workflows are `workflow_dispatch` only, so nothing runs by itself. `legacy-billing` is archived last.
- **Tasks avoid unstable facts.** No task asks about creation times, commit SHAs, who opened an issue, or anything
  GitHub computes and may recompute, such as language statistics.

`toolscale eval` runs `verify-fixture` first and refuses to spend money on a drifted fixture (`--skip-verify` to
override).
