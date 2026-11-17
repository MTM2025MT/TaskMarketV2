# TaskMarket – Progress

Source of truth: [TaskMarket-BUILD-SPEC.md](TaskMarket-BUILD-SPEC.md). Decisions not in the spec: [DECISIONS.md](DECISIONS.md).

_Last updated: 2026-11-17_

## Status

| Phase / task | Status | Commits |
| --- | --- | --- |
| Phase 1 – Skeleton and identity (rows 0.1–0.8, P1, P2) | **Done** | `f11f429`, `d86eb92` (Swagger Authorize button) |
| CI – GitHub Actions, gitleaks, Dependabot | **Done** | `74f5e8b`, `3d41b2a` |
| Dependency updates (Dependabot PRs #1, #4, #3) | **Done** | `afec6ca`, `2345f52`, `2a831a5` |
| Phase 2 – Tasks, offers, bidding, hire (rows 1.1–1.25, P3–P9) | Not started | |
| Phase 3 – Payment and work happy path | Not started | |
| Phase 4 – Cancellation, penalties, rejection, dispute | Not started | |
| Phase 5 – Later (real gateway, frontend, SignalR) | Not planned yet | |

Tests: 27 domain + 18 integration, all green locally and in CI.

## What was built

**Phase 1**
- Solution `TaskMarket.sln` (.NET 10): `src/TaskMarket.Domain`, `.Application`, `.Infrastructure`, `.Api`;
  `tests/TaskMarket.Domain.Tests`, `tests/TaskMarket.Api.IntegrationTests`. Central package versions in
  `Directory.Packages.props`, SDK pinned by `global.json`.
- Domain: `AggregateRoot` / domain events, `UserAccount` (rows 0.1–0.4), `ContractorProfile` (rows 0.5–0.8).
- Application: commands, queries and policies P1 (`SendVerificationTokenPolicy`) and P2 (`ActivateContractorPolicy`),
  validation + logging pipeline behaviors (Mediator), all `Marketplace` options from spec §10 bound and validated.
- Infrastructure: one `AppDbContext` (Identity with `int` keys), outbox written in the same transaction,
  Hangfire outbox processor (every 10 s, per-handler idempotency), JWT + rotating refresh tokens,
  Identity email confirmation sent with MailKit, `InitialCreate` migration, Admin seeding.
- API: controllers, ErrorOr → ProblemDetails, CORS for `http://localhost:5173`, Swagger UI with Bearer
  "Authorize" button and Hangfire dashboard (Development only).

**CI** (`.github/workflows/ci.yml`, on push to `main` and every PR)
- Restore → fail on vulnerable NuGet packages (incl. transitive) → Release build with warnings as errors →
  `dotnet format --verify-no-changes` → domain tests → integration tests against a SQL Server 2022 service
  container → TRX results and Cobertura coverage uploaded as artifacts.
- Separate gitleaks secret-scan job. NuGet cache. Older runs on the same ref are cancelled.
- `.github/dependabot.yml`: weekly NuGet and GitHub Actions updates.

## Routes

System commands (SendVerificationToken, ActivateContractor) are never exposed.

| Method | Route | Auth | Spec row |
| --- | --- | --- | --- |
| POST | `/api/auth/register` | anonymous | 0.1 RegisterAccount |
| POST | `/api/auth/confirm-email` | anonymous | 0.3 ConfirmUserAccount |
| POST | `/api/auth/resend-verification` | anonymous | 0.4 ResendVerificationToken |
| POST | `/api/auth/login` | anonymous | – (sets refresh cookie) |
| POST | `/api/auth/refresh` | refresh cookie | – (rotates cookie) |
| POST | `/api/auth/logout` | refresh cookie | – (revokes token) |
| POST | `/api/contractor-profiles` | any logged-in user | 0.5 SubmitContractorProfile (also resubmit) |
| GET | `/api/contractor-profiles/me` | any logged-in user | read model |
| GET | `/api/admin/contractor-profiles/awaiting-verification?page=&pageSize=` | Admin | read model "Profiles awaiting verification" |
| POST | `/api/admin/contractor-profiles/{id}/verify` | Admin | 0.6 VerifyContractorIdentity |
| POST | `/api/admin/contractor-profiles/{id}/reject` | Admin | 0.7 RejectContractorIdentity |

Development only: `/swagger`, `/openapi/v1.json`, `/hangfire`.

## Run locally

Prerequisites: .NET SDK 10.0.x, SQL Server LocalDB (`(localdb)\MSSQLLocalDB`).

One-time secrets (never in `appsettings*.json`):

```powershell
cd src/TaskMarket.Api
dotnet user-secrets set "Jwt:SigningKey" "<random string, at least 32 bytes>"
dotnet user-secrets set "Seed:Admin:Email" "admin@taskmarket.local"
dotnet user-secrets set "Seed:Admin:Password" "<strong password>"
```

Run (Development migrates the `TaskMarket` database and seeds roles + Admin on startup):

```powershell
dotnet run --project src/TaskMarket.Api --launch-profile http
```

- API: `http://localhost:5065`, Swagger UI: `http://localhost:5065/swagger`, Hangfire: `http://localhost:5065/hangfire`
- With no SMTP host configured, emails (verification links) are written as `.eml` files to
  `src/TaskMarket.Api/App_Data/mail/`.
- In Swagger: log in, copy `accessToken`, click **Authorize**, paste the token only.

Tests:

```powershell
dotnet test                                    # everything
dotnet test tests/TaskMarket.Domain.Tests      # domain only, no database
```

Integration tests create and drop `TaskMarket_IntegrationTests` on LocalDB. To use another SQL Server, set
`TASKMARKET_TEST_CONNECTION` to a full connection string (CI does this).

Same checks as CI:

```powershell
dotnet build -c Release -p:TreatWarningsAsErrors=true
dotnet format --verify-no-changes
dotnet list package --vulnerable --include-transitive
```

New migration: `dotnet ef migrations add <Name> --project src/TaskMarket.Infrastructure --startup-project src/TaskMarket.Api --output-dir Persistence/Migrations`

## Next

Phase 2 (spec §13): rows 1.1–1.25 and policies P3–P9; categories, city and photos on Task; skills and city on
ContractorProfile; chat as plain REST; Bogus seeding. Done when both branches reach ContractorHired, timers
expire offers and close bidding, and an unhired task returns to draft.

## Open items

- **Branch protection on `main` skipped**: the repo is private on the GitHub Free plan, where branch protection
  and rulesets are not available. Needs GitHub Pro or a public repo. Steps are in the CI hand-over
  (require `Build and test` + `Secret scan (gitleaks)`, require PRs, block force pushes).
- **`gh auth setup-git` not run yet**: since the repo went private, git in Claude's terminal cannot use the
  VS Code credential helper. Run `gh auth setup-git` once so plain `git pull`/`git push` work everywhere.
- Swagger UI is not covered by automated tests (only mapped in Development); checked manually.
- Test projects are on xunit v2 with `xunit.runner.visualstudio` 4.x (which targets xunit v3). Works today
  (all tests discovered); consider migrating to xunit v3.
- Outbox messages that exhaust `Outbox:MaxAttempts` are only logged; no Admin view yet.
- `IPaymentGateway` / `FakePaymentGateway` not created yet (Phase 3).
- Local `dotnet-ef` tool is 10.0.12, runtime packages are 10.0.15 (harmless warning): `dotnet tool update -g dotnet-ef`.
