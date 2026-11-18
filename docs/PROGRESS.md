# TaskMarket – Progress

Source of truth: [TaskMarket-BUILD-SPEC.md](TaskMarket-BUILD-SPEC.md). Decisions not in the spec: [DECISIONS.md](DECISIONS.md).

_Last updated: 2026-11-18_

## Status

| Phase / task | Status | Commits |
| --- | --- | --- |
| Phase 1 – Skeleton and identity (rows 0.1–0.8, P1, P2) | **Done** | `f11f429`, `d86eb92` (Swagger Authorize button) |
| CI – GitHub Actions, gitleaks, Dependabot | **Done** | `74f5e8b`, `3d41b2a` |
| Dependency updates (Dependabot PRs #1, #4, #3) | **Done** | `afec6ca`, `2345f52`, `2a831a5` |
| Phase 2 – Tasks, offers, bidding, hire (rows 1.1–1.25, P3–P9) | **Built + owner additions D-051…D-067 – awaiting merge** (PR #5, not merged) | branch `phase-2`: `3b129ee` (domain), `97e743c` (application + infrastructure), `3be2fc2` (API + tests + docs), `1b47b36` (owner additions), review changes |
| Phase 3 – Payment and work happy path | Not started | |
| Phase 4 – Cancellation, penalties, rejection, dispute | Not started | |
| Phase 5 – Later (real gateway, frontend, SignalR) | Not planned yet | |

Tests: 130 domain + 73 integration, all green locally; CI on PR #5.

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

**Phase 2** (decisions D-035 … D-050)
- Domain: `TaskItem` (Draft → OfferPending / Published → BiddingClosed → Assigned, bidding rounds, photo URLs),
  `DirectOffer` and `Bid` on a shared `Negotiation` base (rounds history, §9 price/turn/terminal rules),
  `ChatChannel` + `ChatMessage`, `JobContract` (created by HireContractor, `AwaitingPayment`).
  `ContractorProfile` gains city and skills (category ids).
- Application: user commands for rows 1.1–1.18 and 1.24–1.25 plus `UpdateTaskDraft` (D-036); System commands
  `ExpireDirectOffer`, `MatchContractors`, `RejectOtherBids`, `CloseBidding`, `HireContractor`, `ReturnTaskToDraft`,
  `OpenChatChannel` (all no-op once the state moved on, D-041); policies P3 `OpenChatChannelPolicy`,
  P4 `ExpireDirectOfferPolicy` (timer), P5 `MatchContractorsPolicy`, P6 `CloseBiddingPolicy` (timer),
  P7 `HireContractorPolicy`, P8 `RejectOtherBidsPolicy`, P9 `ReturnTaskToDraftPolicy`; email notification handlers
  (D-046); §11 read models for this phase.
- Infrastructure: EF mappings with rowversion and filtered unique indexes (D-043), owned negotiation rounds, a JSON
  column for photos, a `ContractorSkills` table (D-063), seeded `ServiceCategories`, repositories, read services, `EmailNotificationService`,
  Bogus demo data (D-047), migration `Phase2Marketplace`.
- API: controllers below; database conflicts → 409.
- Smoke-tested once against a throwaway LocalDB database with Hangfire on: migration, demo seeding, matching emails,
  Swagger (39 paths).

**Phase 2 – owner additions** (D-051 … D-059, migration `Phase2Additions`)
- CancelTaskBeforeHire → status Cancelled; ends the open offer and closes open bids (D-051).
- Customer first/last name and phone on registration; names shown in offers, bids and chats (D-052, D-053).
- Task address (street, building, details) required to publish/offer; address and customer phone only for the
  customer and the hired contractor (`TaskDto.private`) (D-053, D-055). Optional budget (D-056).
- Contractor verification document URLs, shown to the Admin (D-054). UpdateContractorProfile after activation (D-057).
- CreatedAtUtc/UpdatedAtUtc on every aggregate, every list newest first (D-058). Optional note on every round (D-059).

**Phase 2 – owner review** (D-060 … D-066, migration `Phase2SkillsAndChat`)
- HireContractor sets the task's date to the agreed date (D-060). UpdateMyAccount (D-061).
- Contractors whose open offer or bid ended are emailed when a task is cancelled (D-062).
- `ContractorSkills` table with an index; matching is a normal indexed query (D-063).
- Chat commands load at most one message; ChatChannel no longer has a rowversion (D-064).

**CI** (`.github/workflows/ci.yml`, on push to `main` and every PR)
- Restore → fail on vulnerable NuGet packages (incl. transitive) → Release build with warnings as errors →
  `dotnet format --verify-no-changes` → domain tests → integration tests against a SQL Server 2022 service
  container → TRX results and Cobertura coverage uploaded as artifacts.
- Separate gitleaks secret-scan job. NuGet cache. Older runs on the same ref are cancelled.
- `.github/dependabot.yml`: weekly NuGet and GitHub Actions updates.

## Routes

System commands (SendVerificationToken, ActivateContractor, ExpireDirectOffer, MatchContractors, RejectOtherBids,
CloseBidding, HireContractor, ReturnTaskToDraft, OpenChatChannel) are never exposed. List endpoints take
`?page=&pageSize=` (max 100).

| Method | Route | Auth | Spec row |
| --- | --- | --- | --- |
| POST | `/api/auth/register` | anonymous | 0.1 RegisterAccount |
| POST | `/api/auth/confirm-email` | anonymous | 0.3 ConfirmUserAccount |
| POST | `/api/auth/resend-verification` | anonymous | 0.4 ResendVerificationToken |
| POST | `/api/auth/login` | anonymous | – (sets refresh cookie) |
| POST | `/api/auth/refresh` | refresh cookie | – (rotates cookie) |
| POST | `/api/auth/logout` | refresh cookie | – (revokes token) |
| POST | `/api/auth/register` body | – | now also `firstName`, `lastName`, `phoneNumber` (D-052, D-053) |
| GET | `/api/accounts/me` | any logged-in user | read: my account, roles, contractor profile status (D-067) |
| PUT | `/api/accounts/me` | any logged-in user | UpdateMyAccount (D-061) |
| POST | `/api/contractor-profiles` | any logged-in user | 0.5 SubmitContractorProfile (also resubmit); body has `city`, `categoryIds`, `verificationDocumentUrls` |
| PUT | `/api/contractor-profiles/me` | Contractor | UpdateContractorProfile (D-057) |
| GET | `/api/contractor-profiles/me` | any logged-in user | read model |
| GET | `/api/admin/contractor-profiles/awaiting-verification?page=&pageSize=` | Admin | read model "Profiles awaiting verification" |
| POST | `/api/admin/contractor-profiles/{id}/verify` | Admin | 0.6 VerifyContractorIdentity |
| POST | `/api/admin/contractor-profiles/{id}/reject` | Admin | 0.7 RejectContractorIdentity |
| GET | `/api/categories` | any logged-in user | service categories (D-039) |
| POST | `/api/tasks` | Customer | 1.1 CreateTaskDraft |
| PUT | `/api/tasks/{id}` | Customer (owner) | UpdateTaskDraft (D-036) |
| GET | `/api/tasks/mine` | Customer | read: my tasks |
| GET | `/api/tasks/open?categoryId=&city=` | Contractor | read model "Open tasks for bidding" |
| GET | `/api/tasks/{id}` | owner, involved contractor, anyone while Published | read |
| POST | `/api/tasks/{id}/publish` | Customer (owner) | 1.10 PublishTask |
| POST | `/api/tasks/{id}/cancel` | Customer (owner) | CancelTaskBeforeHire (D-051) |
| POST | `/api/tasks/{id}/direct-offers` | Customer (owner) | 1.2 SendDirectOffer |
| GET | `/api/tasks/{id}/offers-and-bids` | Customer (owner) | read model "Offers and bids on my task" |
| POST | `/api/tasks/{id}/bids` | Contractor | 1.12 SubmitBid |
| POST | `/api/direct-offers/{id}/accept` · `/decline` | Contractor (of the offer) | 1.3 · 1.4 |
| POST | `/api/direct-offers/{id}/counter` · `/accept-counter` · `/reject-counter` · `/end-negotiation` | either side | 1.6 · 1.7 · 1.8 · 1.9 |
| GET | `/api/direct-offers/mine` | Contractor | read model "My offers" |
| POST | `/api/bids/{id}/withdraw` | Contractor (of the bid) | 1.13 |
| POST | `/api/bids/{id}/counter` · `/accept-counter` · `/reject-counter` · `/end-negotiation` | either side | 1.14 · 1.15 · 1.16 · 1.17 |
| POST | `/api/bids/{id}/accept` | Customer (owner) | 1.18 AcceptBid |
| GET | `/api/bids/mine` | Contractor | read model "My bids" |
| GET | `/api/contractors?categoryId=&city=` | Customer | read model "Available contractors by category and city" |
| GET | `/api/contractors/{id}` | Customer | read model "Contractor public profile" |
| GET | `/api/chats` | any logged-in user | read: my chats (with unread count) |
| GET | `/api/chats/{id}/messages` | participant | read model "Chat messages" |
| POST | `/api/chats/{id}/messages` | participant | 1.24 SendMessage |
| POST | `/api/chats/{id}/messages/{messageId}/read` | recipient | 1.25 MarkMessageAsRead |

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

Optional demo data (Development only, D-047; 5 customers + 8 contractors, `customerN@` / `contractorN@demo.taskmarket.local`):

```powershell
dotnet user-secrets set "Seed:DemoData:Enabled" "true"
dotnet user-secrets set "Seed:DemoData:Password" "<strong password>"
```

Run (Development migrates the `TaskMarket` database and seeds roles + Admin on startup):

```powershell
dotnet run --project src/TaskMarket.Api --launch-profile http
```

- API: `http://localhost:5065`, Swagger UI: `http://localhost:5065/swagger`, Hangfire: `http://localhost:5065/hangfire`
- With no SMTP host configured, emails (verification links) are written as `.eml` files to
  `src/TaskMarket.Api/App_Data/mail/`.
- In Swagger: log in, copy `accessToken`, click **Authorize**, paste the token only.
- The `Phase2Marketplace` migration applies to an existing Phase 1 database. Contractor profiles created before it
  have no city and no skills, so they are not matched until they are recreated (the database can also be dropped).
- A contractor gets the Contractor role in the token after verification: log in again (or refresh) after P2 ran.
- Recreate the local database for Phase 2 (owner's plan): accounts and profiles created before these changes have no
  names, phone, city, skills or documents. The migrations still apply cleanly to an existing database.
- Task, offer, bid and counter requests take the new optional fields: `street`, `building`, `addressDetails`,
  `budget` on drafts; `note` on offers, bids and counters.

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

Owner review of the latest Phase 2 changes (D-060 to D-066; ⚠ D-061), CI on PR #5, then merge (only after owner
approval).
Then Phase 3 (spec §13): rows 2.1–2.3, 2.13–2.17, 2.24–2.27 and policies P10, P11, P16, P19, P20; `IPaymentGateway`
+ `FakePaymentGateway`; add `HireCancelled` to P9 (D-045); ratings and past jobs in the contractor read models (D-048).

## Open items

- **Branch protection on `main` skipped**: the repo is private on the GitHub Free plan, where branch protection
  and rulesets are not available. Needs GitHub Pro or a public repo. Steps are in the CI hand-over
  (require `Build and test` + `Secret scan (gitleaks)`, require PRs, block force pushes).
- Swagger UI is not covered by automated tests (only mapped in Development); checked manually.
- Test projects are on xunit v2 with `xunit.runner.visualstudio` 4.x (which targets xunit v3). Works today
  (all tests discovered); consider migrating to xunit v3.
- Outbox messages that exhaust `Outbox:MaxAttempts` are only logged; no Admin view yet.
- `IPaymentGateway` / `FakePaymentGateway` not created yet (Phase 3).
- **Phase 4:** inactive account state for `account_valid = false` (spec §2), together with suspension (D-065).
- Phase 2: verification documents are URLs only; no upload/storage (like task photos).
- **Phase 3 (do not build before Phase 3):** optional `Comment` on reviews (rows 2.26, 2.27); `RatingAvg` and
  `ReviewCount` on the contractor (ContractorProfile or a read model) and in the contractor read models (D-048).
- Phase 2: P4/P6 timers are not cancelled when the state moves on (they no-op when they fire); Hangfire keeps one
  scheduled job per offer / bidding round.
- Phase 2: emails are plain notices without links (frontend URLs come with the frontend).
- Local `dotnet-ef` tool is 10.0.12, runtime packages are 10.0.15 (harmless warning): `dotnet tool update -g dotnet-ef`.
