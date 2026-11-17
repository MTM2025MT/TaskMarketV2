# TaskMarket – instructions for Claude

- **Always follow [docs/TaskMarket-BUILD-SPEC.md](docs/TaskMarket-BUILD-SPEC.md).** It is the single source of truth.
  Names in it are final. Never invent business rules; use spec §15 assumptions or ask.
- **Work one phase at a time** (spec §13). Inside a phase: Domain + unit tests first, then Application,
  then Infrastructure, then API. At the end of a phase, stop, give a short report (what was built, tests, assumptions)
  and wait for approval before starting the next phase.
- **Never put secrets in `appsettings.json`** (or any committed appsettings file). Use `dotnet user-secrets`
  locally and environment variables in deployment.

## Agreed decisions

- Mediator library: `Mediator` (martinothamar, MIT, source-generated). Not MediatR.
- Test assertions: Shouldly. Not FluentAssertions.
- Test projects: `tests/TaskMarket.Domain.Tests` (pure domain) and `tests/TaskMarket.Api.IntegrationTests`
  (WebApplicationFactory + LocalDB test database, policy tests, end-to-end "Done when" tests).
- Solution file is `TaskMarket.sln` (classic format).
