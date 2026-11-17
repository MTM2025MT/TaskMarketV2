# TaskMarket – Decisions

Decisions that are **not** in [TaskMarket-BUILD-SPEC.md](TaskMarket-BUILD-SPEC.md). One entry per decision, newest last.
Entries marked **⚠ Spec conflict** differ from the letter of the spec and have been reported to the owner.
**✅ Approved by owner** means the owner reviewed the entry and chose to keep it.

---

## Tooling and structure

**D-001 · 2026-11-17 · Mediator library: `Mediator` (martinothamar), not MediatR**
Reason: MediatR v13+ needs a commercial license key; `Mediator` is MIT and source-generated with the same pattern.
Spec §3 allows either.

**D-002 · 2026-11-17 · Assertions: Shouldly, not FluentAssertions**
Reason: FluentAssertions v8+ has a paid commercial license; Shouldly is free. Spec §3 allows either.

**D-003 · 2026-11-17 · Second test project `tests/TaskMarket.Api.IntegrationTests` on LocalDB**
Reason: spec §16 and every "Done when" need end-to-end tests (WebApplicationFactory + real SQL Server);
keeping them out of `Domain.Tests` keeps the domain tests pure and database-free.
**⚠ Spec conflict:** §4 lists one test project (`TaskMarket.Domain.Tests`).
**✅ Approved by owner, 2026-11-17** (keep as is).

**D-004 · 2026-11-17 · Policy unit tests live in the IntegrationTests project**
Reason: avoids a third test project; they use a recording fake `ISender` and need no database.

**D-005 · 2026-11-17 · Solution file is classic `TaskMarket.sln`**
Reason: .NET 10 creates `.slnx` by default; §4 names `TaskMarket.sln`.

**D-006 · 2026-11-17 · Central package management; `Newtonsoft.Json` pinned to 13.0.4**
Reason: one place for versions. Hangfire.Core pulls Newtonsoft.Json 11.0.1, which has a high-severity
advisory (GHSA-5crp-9r3c-p9vr); transitive pinning forces the fixed version.

**D-007 · 2026-11-17 · `global.json` pins the .NET 10 SDK band (`10.0.100`, `latestFeature`)**
Reason: CI runners may have a newer SDK preinstalled; new analyzers there would break the warnings-as-errors build.

## Identity and auth

**D-008 · 2026-11-17 · Email verification token lifetime: 24 h, `Account:EmailConfirmationTokenLifetime`**
Reason: not in spec §10. The same value drives Identity's token provider and the UserAccount expiry rule.

**D-009 · 2026-11-17 · Expired token on ConfirmUserAccount: save, then return the error**
Reason (owner request): the aggregate is saved so `VerificationTokenExpired` reaches the outbox, then the API
returns the error. Covered by a domain test and an integration test.

**D-010 · 2026-11-17 · Roles: Customer on registration, Contractor on ContractorActivated, Admin seeded**
Reason: §15 says one account can be both Customer and Contractor. Every registered account gets Customer; any
confirmed account may submit a contractor profile; the Contractor role is added by ActivateContractor and appears
in the JWT after the next refresh. Admin comes from `Seed:Admin:*` config (user-secrets / env vars).
Note: §7 row 0.5 names the actor "Contractor"; it is read as "an account becoming a contractor", since nobody
has the role before submitting.
**✅ Approved by owner, 2026-11-17** (keep as is).

**D-011 · 2026-11-17 · Login requires a confirmed email; `account_valid` = confirmed && contractor not suspended**
Reason: §2 asks that a suspended contractor or inactive account gets `account_valid = false`.

**D-012 · 2026-11-17 · Refresh token: 7 days, rotated on every refresh, stored hashed**
Reason: not in spec. 64 random bytes, SHA-256 hash in `RefreshTokens`; reuse of a rotated token revokes all of the
user's tokens. Cookie `taskmarket_refresh`: HttpOnly, Secure, SameSite=Strict, path `/api/auth`.
Access token stays 15 min (spec §2). Setting: `Jwt:RefreshTokenDays`.

**D-013 · 2026-11-17 · Token times use the system clock; domain rules use `IClock`**
Reason: the JWT bearer middleware validates lifetimes against real time, so tokens must too; tests move `IClock`.

**D-014 · 2026-11-17 · Expired or invalid verification token returns 400 (Validation)**
Reason: a bad link is invalid input for the guest.
**⚠ Spec conflict (possible):** §14 maps "Conflict (invalid state)" to 409; an expired token could be read as an
invalid state. Already-confirmed accounts do return 409.
**✅ Approved by owner, 2026-11-17** (keep 400).

**D-015 · 2026-11-17 · 401 Unauthorized added to the ErrorOr → ProblemDetails mapping**
Reason: bad credentials and bad refresh tokens; §14 only lists 400/404/409/403.

**D-016 · 2026-11-17 · Phase 1 ContractorProfile fields: display name, phone, bio; one profile per account**
Reason: city, skills and categories arrive in Phase 2 (§13). Submitting again after a rejection resubmits the same
profile through the same `POST /api/contractor-profiles`.

**D-017 · 2026-11-17 · Admin seeding uses `UserAccount.CreatePreconfirmed` (no events)**
Reason: seeding must not send a verification email. Only used by startup seeding, never by commands.
**⚠ Spec conflict:** §5 says every state change raises the §7 events; this seed-only factory raises none.
**✅ Approved by owner, 2026-11-17** (keep as is).

## Building blocks

**D-018 · 2026-11-17 · Outbox: per-handler consumer records, 5 attempts, retry on the next run**
Reason: §5 requires idempotent handlers. `OutboxMessageConsumers` (message id + handler name) stops a retry from
re-running a handler that already succeeded. Policies throw `PolicyCommandFailedException` when their command
fails so the message is retried. Settings: `Outbox:MaxAttempts`, `Outbox:BatchSize`.

**D-019 · 2026-11-17 · Outbox job runs every 10 seconds (`Outbox:Cron` = `*/10 * * * * *`)**
Reason: verification emails should not wait a full minute.

**D-020 · 2026-11-17 · SendVerificationToken does nothing if confirmed or a valid token was already sent**
Reason: makes P1 safe to run twice (no second email). ResendVerificationToken (0.4) always sends.

**D-021 · 2026-11-17 · `DeleteBehavior.Restrict` for our own entities only; Identity tables keep cascade**
Reason: §2 asks for Restrict in the new EF configurations; forcing it on Identity's own tables would block
normal Identity operations.

**D-022 · 2026-11-17 · Email without an SMTP host is written to `App_Data/mail` as `.eml`**
Reason: local development without an SMTP server. SMTP credentials only via user-secrets / env vars.

## API

**D-023 · 2026-11-17 · OpenAPI via `Microsoft.AspNetCore.OpenApi` + Swashbuckle SwaggerUI, Bearer Authorize button**
Reason: built-in .NET 10 document generation; the Bearer lock is added only to `[Authorize]` endpoints and the UI
remembers the token. Development only (§14).

**D-024 · 2026-11-17 · Admin list route is `GET /api/admin/contractor-profiles/awaiting-verification`**
Reason: matches the §11 read model name; the planned `?status=` filter was dropped as unneeded.

## Deferred

**D-025 · 2026-11-17 · `IPaymentGateway` deferred to Phase 3**
Reason: added together with `FakePaymentGateway`, rather than an empty interface now. (The Phase 1 plan said
"interface only"; spec §4 lists it under Application/Common, which Phase 3 will satisfy.)

**D-026 · 2026-11-17 · Bogus seeding deferred to Phase 2**
Reason: categories and tasks do not exist yet; only roles and the Admin user are seeded now.

## CI and repository

**D-027 · 2026-11-17 · CI integration tests use a SQL Server 2022 service container**
Reason: owner requirement. SA password from the `CI_SQL_PASSWORD` secret; the test connection string is read from
`TASKMARKET_TEST_CONNECTION`, defaulting to LocalDB locally. SQL readiness is checked with `sqlcmd` inside the
container so the password never appears on the host command line.

**D-028 · 2026-11-17 · Test fixture generates the JWT key and Admin password per run**
Reason: no credential-like literals in the repository, so gitleaks needs no allowlist.

**D-029 · 2026-11-17 · `CI_SQL_PASSWORD` is also a Dependabot secret**
Reason: Dependabot PRs only receive Dependabot secrets, never Actions secrets; without it their CI stops at the
secret check. The CI error message now says which secret page to use.

**D-030 · 2026-11-17 · Dependabot groups and version limits**
Reason: fewer PRs. Groups `test-tools` and `microsoft-platform` (the latter excludes test packages, so two PRs never
bump the same line). Major updates of `Microsoft.AspNetCore.*`, `Microsoft.EntityFrameworkCore*` and
`Microsoft.Extensions.*` are ignored to stay on .NET 10 / EF Core 10 (§3).

**D-031 · 2026-11-17 · PR #4 replaced PR #2**
Reason: after #1 merged, the only remaining update in #2 (OpenApi 10.0.12 → 10.0.15) was re-created by Dependabot as
#4 on top of the new `main`. #4 was merged; #2 was closed as superseded.

**D-032 · 2026-11-17 · Dependency PRs: squash merge, pinned to the tested commit, rebased if behind**
Reason: `gh pr merge --squash --match-head-commit <sha>` merges only the commit CI tested; a PR behind `main` is
rebased and re-tested first.

**D-033 · 2026-11-17 · Use the GitHub CLI as git credential helper (`gh auth setup-git`)**
Reason: the repo is private; the default helper in Claude's terminal cannot reach VS Code's credential socket.
Status: recommended, **not applied yet** (git config still uses `manager`). Until then, git commands in Claude's
terminal pass `gh auth git-credential` as a one-off helper.

**D-034 · 2026-11-17 · Branch protection on `main` skipped for now**
Reason: the repo is private on the GitHub Free plan, where branch protection and rulesets are unavailable.
Revisit with GitHub Pro or a public repo.
