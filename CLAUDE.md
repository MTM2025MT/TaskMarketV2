# TaskMarket – instructions for Claude

## Every session

- **At the start of every session read** [docs/TaskMarket-BUILD-SPEC.md](docs/TaskMarket-BUILD-SPEC.md),
  [docs/PROGRESS.md](docs/PROGRESS.md) and [docs/DECISIONS.md](docs/DECISIONS.md).
- **At the end of every phase or task, before committing:** update `docs/PROGRESS.md` (status, what was built,
  routes, how to run, next, open items) and add new entries to `docs/DECISIONS.md` (date, decision, reason).
  Update existing entries instead of duplicating them.
- **If a decision ever contradicts the spec**, record it in `docs/DECISIONS.md` marked "⚠ Spec conflict" and
  tell the owner explicitly.

## Rules

- **Always follow [docs/TaskMarket-BUILD-SPEC.md](docs/TaskMarket-BUILD-SPEC.md).** It is the single source of truth.
  Names in it are final. Never invent business rules; use spec §15 assumptions or ask.
- **Work one phase at a time** (spec §13). Inside a phase: Domain + unit tests first, then Application,
  then Infrastructure, then API. At the end of a phase, stop, give a short report (what was built, tests, assumptions)
  and wait for approval before starting the next phase.
- **Never put secrets in `appsettings.json`** (or any committed appsettings file). Use `dotnet user-secrets`
  locally and environment variables in deployment.
- **Delete a branch after its PR is merged**, both locally and on `origin`.

Agreed tooling and every other decision not in the spec (Mediator, Shouldly, test projects, `.sln`, CI, ...)
are in [docs/DECISIONS.md](docs/DECISIONS.md).
