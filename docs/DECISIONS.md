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
Status: **changed in Phase 4c** (D-125, owner decision): a suspension no longer makes `account_valid` false; only an unconfirmed
or missing account does.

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
Status: **done in Phase 3a**, see D-082 and D-084.

**D-026 · 2026-11-17 · Bogus seeding deferred to Phase 2**
Reason: categories and tasks do not exist yet; only roles and the Admin user are seeded now.
Status: **done in Phase 2**, see D-047.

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
Status: **applied** (owner ran `gh auth setup-git` on 2026-11-17). Plain `git push`/`git pull` now work.

**D-034 · 2026-11-17 · Branch protection on `main` skipped for now**
Reason: the repo is private on the GitHub Free plan, where branch protection and rulesets are unavailable.
Revisit with GitHub Pro or a public repo.

## Phase 2 – Marketplace (tasks, offers, bidding, hire)

**D-035 · 2026-11-17 · SendDirectOffer also moves the Task `Draft → OfferPending`**
Reason (owner choice in planning): P9 returns the task to Draft when a direct offer ends, so the task must leave Draft
when the offer is sent. The SendDirectOffer handler changes both aggregates (same module, one transaction); the Task
raises no event of its own. One open direct offer per task; PublishTask is refused while OfferPending.
**⚠ Spec conflict:** §5 says every state change raises exactly the §7 events; this Task change raises none.
**✅ Approved by owner, 2026-11-17.**

**D-036 · 2026-11-17 · New Customer command UpdateTaskDraft → TaskDraftUpdated (Draft only)**
Reason (owner choice in planning): without it a task returned to Draft with a past ScheduledDate could never be
published or offered again. Route `PUT /api/tasks/{id}`.
**⚠ Spec conflict:** the command and event are not in §7.
**✅ Approved by owner, 2026-11-17.**

**D-037 · 2026-11-17 · Task photos are URLs**
Reason (owner choice): at most 10 absolute http/https URLs, set on create/update draft, stored as a JSON column.
No file upload or storage abstraction yet.
**✅ Approved by owner, 2026-11-17.**

**D-038 · 2026-11-17 · Guard rules: no self-dealing, one open bid per contractor, bids only while Published**
Reason (owner choice, not in spec): a contractor account can't bid on or get a direct offer for its own task (§15 lets
one account be both); at most one non-terminal bid per contractor per task (backed by a filtered unique index); every
bid command needs the task Published **and** the bid's bidding round = the task's current round, so bids left open
when bidding closes without a hire can no longer be acted on.
**✅ Approved by owner, 2026-11-17.**

**D-039 · 2026-11-17 · Service categories are seeded reference data; city is free text**
Reason: §2 asks for categories but they are not an aggregate. `ServiceCategories` (int id, name, 10 rows) is seeded
by the migration; read-only `GET /api/categories`, no admin CRUD. City is trimmed free text compared with SQL Server's
case-insensitive collation. Contractor skills are the category ids, stored in the `ContractorSkills` table (D-063;
a JSON column was used at first).
**✅ Approved by owner, 2026-11-17.**

**D-040 · 2026-11-17 · HireContractor creates the JobContract and marks the Task Assigned in one transaction**
Reason: row 1.21 names both ("JobContract (created) + Task marked Assigned"). Idempotent by the source offer/bid id
(unique index on `JobContracts.SourceId`).
**⚠ Spec conflict (possible):** §4 says a module never changes another module's aggregate directly; this Execution
command changes a Marketplace aggregate. Read as the explicit exception of row 1.21 (the command is sent by P7).
**✅ Approved by owner, 2026-11-17.**

**D-041 · 2026-11-17 · System commands carry their cause and do nothing once the state moved on**
Reason: §5/§16 idempotency. `ReturnTaskToDraft(TaskId, DirectOfferId?, BiddingRound?)` returns the task only for that
offer or round; `CloseBidding(TaskId, BiddingRound)` and `MatchContractors(TaskId, BiddingRound)` only act in that
round; CloseBidding without an accepted bid waits for `BiddingEndsAtUtc`. If the hire (P7) is processed before P8's
CloseBidding, the task is already Assigned and no BiddingClosed event is raised (nothing is open any more).
**✅ Approved by owner, 2026-11-17.**

**D-042 · 2026-11-17 · Negotiation semantics**
Reason: §9 does not say which accept command applies after counters. AcceptDirectOffer / DeclineDirectOffer /
AcceptBid act only on the original, uncountered offer/bid; after a counter use AcceptCounter*/RejectCounter*.
A rejected counter is not terminal: the rejecting side may counter with any positive price, the last sender only with
an improved price. Counters may change the proposed date freely. ExpireDirectOffer (P4) fires only if the contractor
has not acted on the offer at all; the timeout counts from when the offer was sent.
**✅ Approved by owner, 2026-11-17.**

**D-043 · 2026-11-17 · Optimistic concurrency and filtered unique indexes; conflicts → 409**
Reason: two requests on the same aggregate (e.g. two bids accepted at once). Shadow `rowversion` on Tasks,
DirectOffers, Bids, JobContracts (not ChatChannels, see D-064); filtered unique indexes: one open direct offer per task, one open bid
per contractor and task, one accepted bid per bidding round, one chat per task+customer+contractor, one contract per
source. `DbUpdateConcurrencyException` and unique-index violations are mapped to 409 ProblemDetails
(`code: Concurrency.Conflict`) by an API exception handler.
**✅ Approved by owner, 2026-11-17.**

**D-044 · 2026-11-17 · JobContract in Phase 2 is created only, state `AwaitingPayment`**
Reason: payment, work, cancel and dispute rows belong to Phases 3 and 4. Every contract counts as active for
ReturnTaskToDraft until cancellation exists.
**✅ Approved by owner, 2026-11-17.**
Status: since Phase 3a a contract with status `HireCancelled` is no longer active (D-075).

**D-045 · 2026-11-17 · P9's `HireCancelled` trigger deferred to Phase 3**
Reason: HireCancelled (row 2.3) does not exist yet.
**✅ Approved by owner, 2026-11-17.**
Status: **done in Phase 3a**, see D-075.

**D-046 · 2026-11-17 · Notifications via `INotificationService` (email)**
Reason: §12 names `INotificationService`. Implemented over `IEmailSender`. Notification handlers (not policies: they
send no commands) for TaskMatchedWithContractors (row 1.11), DirectOfferSent, ContractorHired and
TaskCancelledBeforeHire (D-062). Delivery is
at-least-once (a retried outbox message may send an email twice).
**✅ Approved by owner, 2026-11-17.**

**D-047 · 2026-11-17 · Bogus demo data: Development only, `Seed:DemoData:Enabled`**
Reason: D-026. 5 customers and 8 active contractors (`customerN@` / `contractorN@demo.taskmarket.local`), 3 tasks per
customer (one published). Password from `Seed:DemoData:Password` (user-secrets). Runs once. Accounts and profiles are
created without events (like D-017); published tasks keep their events so P5/P6 run.
**✅ Approved by owner, 2026-11-17.**

**D-048 · 2026-11-17 · Rating and past jobs are empty in contractor read models until Phase 3**
Reason: reviews and completed work do not exist yet; `rating` is null, `reviewCount` 0, `pastJobs` [].
**✅ Approved by owner, 2026-11-17.**
Status: **done in Phase 3b**, see D-103.

**D-049 · 2026-11-17 · Chat: REST only, per-message read by the recipient**
Reason: §13 "plain REST first". Messages are child entities of ChatChannel; MarkMessageAsRead only by the
recipient (409 for the sender), already read → success without a new event.
**✅ Approved by owner, 2026-11-17.**

**D-050 · 2026-11-17 · Task visibility and extra read endpoints**
Reason: needed by a client, not business rules. `GET /api/tasks/mine`, `GET /api/tasks/{id}` (visible to the
customer, to contractors with an offer/bid/contract on it, and to everyone while Published), `GET /api/chats`.
"Offers and bids on my task" is one paginated list (Kind = DirectOffer | Bid), newest first (D-058).


**✅ Approved by owner, 2026-11-17.**

## Phase 2 – owner additions (2026-11-17)

The owner sent these nine requests on 2026-11-17, after the first Phase 2 report, in one message. None of them had
reached Claude earlier in the session, so none were in the first Phase 2 build.

**D-051 · 2026-11-17 · CancelTaskBeforeHire (Customer) → TaskCancelledBeforeHire, status Cancelled**
Reason: owner request. Only the task's customer, only in Draft, OfferPending or Published (`POST /api/tasks/{id}/cancel`).
In the same transaction the open direct offer is ended (`DirectOfferNegotiationEnded`, by the customer) and every open
bid is closed (`BidRejected`); P9 then finds the task Cancelled and does nothing, the P6 timer too. Refused with 409
`Task.AgreementPending` when an offer or bid was already accepted but the hire is not processed yet (otherwise P7
would fail on a cancelled task), and with 409 `Task.CannotCancel` in any other status. Cancelled is terminal.
**⚠ Spec conflict:** command, event and the Cancelled status are not in §7 (row 2.4 CancelTask is the after-hire
cancellation on JobContract, Phase 4).
**✅ Approved by owner, 2026-11-18**, including the 409 while an accepted offer or bid waits for hire.

**D-052 · 2026-11-17 · Customer first name and last name on registration**
Reason: owner request. Required on 0.1 RegisterAccount (max 100 each), stored on UserAccount, shown to the contractor
in offers and bids (`NegotiationDto.customerFirstName/LastName`), in chats (`ChatChannelDto`) and, after hire, in the
task's private details. Accounts created before this change have empty names; the seeded Admin is "TaskMarket Admin".
Extends the input of row 0.1; no new command or event.

**D-053 · 2026-11-17 · Customer phone number, visible to the contractor only after hire**
Reason: owner request. Interpretation (the request did not say where it is entered): **required on registration**,
like the names, because every account is a customer (§15). Digits, spaces, parentheses, dashes, optional leading +,
max 30. Shown only in `TaskDto.private.customerPhoneNumber`, which is filled for the task's customer and for the
hired contractor. Seeded Admin and accounts created before this change have no phone (null). It can be changed with
UpdateMyAccount (D-061).
**✅ Interpretation approved by owner, 2026-11-18.**

**D-054 · 2026-11-17 · Contractor verification documents**
Reason: owner request. SubmitContractorProfile (first time and resubmission) requires 1 to 10 absolute http/https
document URLs, stored on ContractorProfile (JSON column) and shown to the Admin in "Profiles awaiting verification"
and to the contractor on `/api/contractor-profiles/me`. No upload; URLs only, like task photos (D-037).
UpdateContractorProfile does not change them.

**D-055 · 2026-11-17 · Full task address; only the city is public before hire**
Reason: owner request. Task gets Street (max 200), Building (max 100) and optional AddressDetails (max 500; floor,
apartment, ...). Street and Building are required to publish or send a direct offer (`Task.StreetRequired`,
`Task.BuildingRequired`), like category, city and date. The address is returned only in `TaskDto.private`, filled for
the task's customer and for the hired contractor (the contractor of the task's JobContract); every other view,
including "Open tasks for bidding", shows the city only. Interpretation: "details" is optional.
**✅ Interpretation approved by owner, 2026-11-18.**

**D-056 · 2026-11-17 · Optional task budget**
Reason: owner request. `Budget` (decimal(18,2), > 0 when given) on the draft; shown in every task view, including
"Open tasks for bidding". It does not limit offer or bid prices.

**D-057 · 2026-11-17 · UpdateContractorProfile (Contractor) → ContractorProfileUpdated**
Reason: owner request. `PUT /api/contractor-profiles/me`, Contractor role, only an Active profile: changes city,
skills, bio and phone; status stays Active, no re-verification. Display name and documents are not changed by it
(they belong to the verified identity). Matching (P5) uses the new city and skills from the next publish on.
**⚠ Spec conflict:** command and event are not in §7.
**✅ Approved by owner, 2026-11-18.**

**D-058 · 2026-11-17 · CreatedAtUtc and UpdatedAtUtc on every aggregate; lists newest first**
Reason: owner request. Both live in `AggregateRoot`: set by the factory, `UpdatedAtUtc` moves with every raised event
and with the few changes that raise no event (D-035 reserve, D-040 assign). All aggregates have them (UserAccount,
ContractorProfile, Task, DirectOffer, Bid, ChatChannel, JobContract); the existing `RegisteredAtUtc`, `SubmittedAtUtc`,
`HiredAtUtc` stay. Every list is sorted by `CreatedAtUtc` descending (ties by id): my tasks, open tasks (was: bidding
end), offers and bids, my offers, my bids, available contractors (was: name), chats (was: last message), profiles
awaiting verification (was: oldest first). Chat messages: newest `SentAtUtc` first. Categories stay alphabetical
(reference data, not an aggregate). Migration `Phase2Additions` backfills existing rows from their existing dates.

**D-059 · 2026-11-17 · Optional note on every direct offer, bid and counter round**
Reason: owner request. `Note` (max 500) on SendDirectOffer, SubmitBid, SubmitCounterOffer and SubmitCounterBid,
stored on each negotiation round; the offer/bid also exposes the latest round's note. The *Sent/*Submitted events
carry it. Accept, reject, decline and end take no note.

## Phase 2 – owner review of the field checklist (2026-11-18)

**D-060 · 2026-11-18 · HireContractor sets the task's ScheduledDateUtc to the agreed date**
Reason: owner decision, so the task and the contract always match. The agreed date is the proposed date of the
accepted offer, bid or counter; it is set in the same transaction as `Assigned` (row 1.21, D-040).

**D-061 · 2026-11-18 · UpdateMyAccount → UserAccountUpdated**
Reason: owner request. `PUT /api/accounts/me`, any logged-in user: first name, last name and phone, with the same
rules as registration. Offers, bids, chats and the hired contractor's task view show the new values. The event
carries only the account id, so no personal data goes to the outbox.
**⚠ Spec conflict:** command and event are not in §7. Requested by the owner.

**D-062 · 2026-11-18 · Contractors are notified when a task is cancelled before hire**
Reason: owner decision. `TaskCancelledBeforeHire` lists the contractors whose offer or bid was still open and was
ended or closed by the cancellation; a notification handler emails each of them once. Contractors whose offer or bid
had already closed (for example a withdrawn bid) get nothing. Delivery is at-least-once (D-046).

**D-063 · 2026-11-18 · Contractor skills are stored in a `ContractorSkills` table**
Reason: owner decision, so matching by category is a normal indexed query. Rows (`ContractorProfileId`, `CategoryId`)
with that pair as primary key, a foreign key to `ServiceCategories`, and index
`IX_ContractorSkills_CategoryId_ContractorProfileId`. `ContractorSkill` is part of the ContractorProfile aggregate, and
a change only inserts or deletes the skills that differ. The API is unchanged (`categoryIds`, now always ascending).
Migration `Phase2SkillsAndChat` copies existing JSON values (ignoring duplicates and unknown categories) before
dropping the column, and its rollback restores the JSON. Replaces the JSON column of D-039.

**D-064 · 2026-11-18 · Chat commands load at most one message; no rowversion on ChatChannel**
Reason: owner request. SendMessage loads only the channel, MarkMessageAsRead loads the channel and that one message,
and reading messages is paginated (newest first, at most 100 per page). This is now covered by tests.
Since D-058 every message also updates the channel row, so its `rowversion` would have made two people sending at the
same moment fail with 409. The rowversion is removed from ChatChannels: messages are independent rows, and the channel
has no rule that depends on its other messages. If two updates race, the later `UpdatedAtUtc` simply wins.

**D-065 · 2026-11-18 · Inactive account state deferred to Phase 4**
Reason: owner decision. §2 mentions inactive accounts for `account_valid = false`; it will be handled with suspension
in Phase 4 (open item in PROGRESS.md). Until then `account_valid` stays as in D-011.
Status: Phase 4c kept the login of a suspended contractor (D-125); no separate "inactive" state was needed.

**D-066 · 2026-11-18 · Bids have no timeout of their own**
Reason: owner decision. Open bids end with the bidding window, the hire, withdrawal, or the task's cancellation.

**D-067 · 2026-11-18 · `GET /api/accounts/me`**
Reason: owner request, so a client can show and pre-fill the caller's account. Any logged-in user. Returns email, first
name, last name, phone (null for the seeded Admin), roles and the contractor profile status (null without a profile).
Roles are read from the database, so a new Contractor role shows here before the access token is refreshed; the token
itself still needs a refresh to use it (D-010). Read model only, no command or event.

**D-068 · 2026-11-18 · Phase PRs: merge commit, pinned to the tested commit**
Reason: PR #5 was merged on the owner's instruction after CI passed on its last commit. A merge commit keeps the
individual commits cited in PROGRESS.md; `--match-head-commit` merges only what CI tested. Dependency PRs stay squash
merged (D-032).

## Phase 3 – split

**D-069 · 2026-11-19 · Phase 3 is built as Phase 3a and Phase 3b**
Reason: owner instruction. Together they cover every row and policy of spec §13 Phase 3, in the same order.
- **Phase 3a:** `IPaymentGateway` + `FakePaymentGateway` (configurable success/failure, no real provider), rows 2.1 to
  2.3, policies P10 and P11.
- **Phase 3b:** rows 2.13 to 2.17 and 2.24 to 2.27, policies P16, P19, P20, the optional review `Comment`, `RatingAvg`
  and `ReviewCount`.

Phase 3b starts only after the owner approves Phase 3a (CLAUDE.md, spec §0). The §13 "Done when" sentence for Phase 3
is reached at the end of Phase 3b.

## Phase 3a – payment and escrow funding

The owner was away during this phase and asked for the safest option that matches the spec, marked for review. The owner
reviewed them on 2026-11-19: most were approved, and D-073, D-079 and D-083 were changed (see each entry). A second review
the same day approved D-087 and D-088 and changed D-086 and D-083 again. A third review approved D-086, D-083 and D-092
and asked for D-094, which the owner then approved. No Phase 3a entry is waiting for review.

**D-070 · 2026-11-19 · EscrowPayment is created by the first AuthorizePaymentMethod and has two in-progress states**
Reason: §7 has no creation event. The row (one per contract, unique index) is saved before the gateway is called, so the
idempotency key exists first and a crash cannot lose a call. `Authorizing` and `Capturing` mean "gateway call started,
result not recorded yet". Entering them raises no event; the §7 events are raised when the result arrives.
**⚠ Spec conflict:** §5 says every state change raises the §7 events; these two internal changes raise none (like D-035).
The same applies to `Voiding` (D-083).
**✅ Approved by owner, 2026-11-19.**

**D-071 · 2026-11-19 · Idempotency keys carry the attempt: `{EscrowPaymentId}:authorize-{n}`, `{EscrowPaymentId}:capture-{n}`**
Reason: §5 fixes the form `{EscrowPaymentId}:{operation}`, and rows 2.1 and 2.2 allow retries. With one fixed key a real
provider would replay the first decline forever. `n` grows only after a definite decline. A call with an unknown outcome
keeps its key, so it cannot charge twice. One capture belongs to one authorization attempt. The void of D-083 uses
`{EscrowPaymentId}:void-{n}`.
**⚠ Spec conflict (possible):** the operation part includes the attempt number.
**✅ Approved by owner, 2026-11-19.**

**D-072 · 2026-11-19 · After EscrowFundingFailed the customer retries by authorizing again**
Reason: row 2.2 says "retry within the payment window" but names no trigger, and no policy listens to EscrowFundingFailed.
A declined capture usually needs another payment method, so AuthorizePaymentMethod is allowed again and P11 then captures
for the new attempt. The customer is emailed. There is no automatic retry of a definite decline, which avoids inventing a
retry schedule. Not after a capture with an unknown outcome (D-086).
**✅ Approved by owner, 2026-11-19.**

**D-073 · 2026-11-19 · Unknown gateway outcomes: same key, at most `PaymentMaxRetries` (30) retries, then Admin**
Reason: after a timeout the money may or may not have moved. An unknown authorization returns 503; since the third review
it waits for confirmation and the customer's retry first asks the gateway about that key (D-094). An unknown capture is repeated every `Marketplace:PaymentRetryDelay` (1 minute) by sending the same
`CaptureEscrowFunds` command again, so **every automatic retry uses the same idempotency key** and a lost response can
never cause a second charge; a new key is used only when the customer starts a new attempt (D-071). The retries are
counted on the EscrowPayment (`GatewayRetryCount`). After `Marketplace:PaymentMaxRetries` retries (default 30, so 31 calls
in about 30 minutes) the capture waits for confirmation (D-086). While a capture is being retried, CancelHire waits and
checks again after `PaymentRetryDelay`, even past the payment window. If the capture succeeds instead, the contract is
funded. Voids (D-083) and refunds (D-091) follow the same retry rule and alert the Admins when it runs out.
Tests: a capture whose response was lost is retried with the same key and the fake shows exactly one charge; 31 unknown
outcomes lead to `AwaitingConfirmation`.
Changed on owner review, 2026-11-19 (was: no limit). The 1-minute delay was approved as is. Second review: what happens
after the limit is now D-086 (was: failed with `NeedsAdmin` and an Admin alert).
**⚠ Spec conflict:** `PaymentRetryDelay` and `PaymentMaxRetries` are not in §10 (the owner asked for `PaymentMaxRetries`).

**D-074 · 2026-11-19 · CaptureEscrowFunds and CancelHire of one contract run one at a time**
Reason: each checks the other's state (different aggregates, so `rowversion` cannot protect the pair). Starting a capture
and deciding CancelHire both run in a transaction holding a SQL Server application lock named after the contract
(`sp_getapplock`, 10 s timeout). The gateway is called after the lock is released, so no transaction stays open during a
provider call. VoidAuthorization (D-083) starts under the same lock.

**D-075 · 2026-11-19 · P9 on HireCancelled; the cancelled contractor loses the private task details**
Reason: closes D-045. ReturnTaskToDraft now also carries the job contract id, and the task returns only for that contract.
The task keeps the agreed date and can be offered or published again, creating a new contract. A cancelled contract no
longer counts as active or as "the hired contractor", so its contractor stops seeing the address and phone (D-053, D-055).

**D-076 · 2026-11-19 · The payment deadline is stored on the contract and carried by ContractorHired**
Reason: `PaymentDueAtUtc` = hire time + `PaymentWindow`, fixed at hire, so P10 and the payment checks always agree even if
the setting changes later. Migration `Phase3aPayments` gives existing contracts hire time + 24 h. Contracts hired before
this migration have no P10 timer (their ContractorHired was already processed), so they are never auto-cancelled;
recreate the local database as planned for Phase 2.
**✅ Approved by owner, 2026-11-19.**

**D-077 · 2026-11-19 · API results of AuthorizePaymentMethod: 200, 409 when declined, 503 when unknown**
Reason: `POST /api/job-contracts/{id}/authorize-payment`. A decline is saved first and then returned as 409
`EscrowPayment.AuthorizationDeclined` (same approach as D-009), so a client can never read it as paid. 200 means authorized;
funding continues in the background and is read from the contract. ErrorOr `Failure` now maps to 503.
**⚠ Spec conflict:** §14 does not list 503.
**✅ Approved by owner, 2026-11-19.**

**D-078 · 2026-11-19 · The payment method is an opaque token and is not stored**
Reason: §7 does not define the input. The API takes `paymentMethodToken` (max 200 characters) from the provider's client
side and passes it to the gateway only. Card details never reach this API. The token is not saved, logged or put in events.
The final shape depends on the real provider (spec Phase 5).
**✅ Approved by owner, 2026-11-19.**

**D-079 · 2026-11-19 · JobContract gets its own status `Funded`, set only by the policy on EscrowFunded**
Reason (owner decision): the Execution module must not read escrow state for its workflow decisions. A policy
(`MarkContractFundedPolicy`) listens to `EscrowFunded` and sends the System command `MarkContractFunded(JobContractId,
EscrowPaymentId)`, which moves the contract `AwaitingPayment → Funded`, sets `FundedAtUtc` and raises
`ContractMarkedFunded`. Before copying, the command checks the escrow, the source of truth (D-089): it must belong to this
contract, be `Funded`, and hold exactly the contract price. Otherwise the contract is not changed, every Admin is emailed
(D-088), and the command reports success so the outbox does not retry data that will not change. Running it twice does
nothing. It is allowed after the payment window, because a capture can be confirmed late (D-073). No API endpoint can set
`Funded` (covered by a test over all write routes). StartWork (Phase 3b) checks `JobContract.Status` only. CancelHire still
reads the escrow, because cancelling is a money decision (D-089): a funding that the outbox has not copied yet must still
stop the cancellation. Migration `Phase3aOwnerReview` gives existing funded contracts the copy with the same checks.
Changed on owner review, 2026-11-19 (was: the contract stays `AwaitingPayment` and "funded" is read from the escrow).
**⚠ Spec conflict:** the command, the event `ContractMarkedFunded`, the status `Funded` and the policy are not in §7 and §8
(requested by the owner).

**D-080 · 2026-11-19 · Contract read model; the contractor sees only whether escrow is funded**
Reason: §11 "Contract status, scheduled date, escrow state". `GET /api/job-contracts/{id}` and `/mine` for the contract's
two parties. The customer sees status, attempt and failure code. The contractor sees `Funded` or `Pending`, because a
declined payment is the customer's private information. Gateway references are never returned. Both also see the contract
status (now including `Funded`) and `fundedAtUtc`.
**✅ Approved by owner, 2026-11-19.**

**D-081 · 2026-11-19 · Payment notifications**
Reason: §12 asks for notifications on payment. Email on EscrowFunded (both sides), EscrowFundingFailed (customer, because the
capture runs in the background) and HireCancelled (both sides). A declined authorization needs no email: the customer gets
the 409 at once. The "pay again" email is not sent once the hire is cancelled or the payment window is over. When the hire
is cancelled at the confirmation deadline (D-086) both sides are told the job will not happen because the payment could
not be confirmed, and the customer that a later confirmed payment is refunded automatically; the refund itself is emailed
too (D-091). Admin alerts: D-088. Delivery is at-least-once (D-046).

**D-082 · 2026-11-19 · FakePaymentGateway: settings, and refused in Production**
Reason: §3 asks for configurable success/failure. `Payments:Fake:AuthorizeOutcome`, `CaptureOutcome` and `RefundOutcome`
are `Succeed`, `Decline`, `Unavailable`, `SucceedButResponseLost` (D-090) or `SucceedButNeverAnswer` (D-092), and
`StatusLookupDown` makes the status lookup answer Unknown; all apply without a restart. Void always succeeds (D-083). The
fake moves no money, so an API running in the Production environment stops at startup unless
`Payments:Fake:AllowInProduction` is true.
**✅ Approved by owner, 2026-11-19.**

**D-083 · 2026-11-19 · The authorization of a cancelled hire is voided**
Reason (owner decision): a real provider keeps the hold on the customer's card until it expires. `IPaymentGateway` gains
`VoidAuthorizationAsync` (a no-op success in `FakePaymentGateway`). A policy (`VoidAuthorizationPolicy`) on `HireCancelled`
and on `EscrowFundingFailed` sends the System command `VoidAuthorization(JobContractId)`. It acts only when the contract is
`HireCancelled` and an escrow exists, and like a capture it records `Voiding` before calling the gateway with key
`{EscrowPaymentId}:void-{n}`:
- `Authorized`, or `FundingFailed` whose hold was not voided yet: the hold is voided → `Voided`, event `AuthorizationVoided`.
- The provider declines, or gives no answer within `PaymentMaxRetries` (same key, D-073) → `VoidFailed`, `NeedsAdmin`, event
  `AuthorizationVoidFailed`, every Admin is emailed.
- An authorization that never got an answer (`Authorizing`) is **not** failed at cancellation any more: the hourly job asks
  the gateway about it and voids its hold if it was granted (D-094, third review; was: `VoidFailed` and an Admin alert).
- A capture waiting for confirmation (D-086) is **not** voided at cancellation, because voiding could hide a charge. The
  confirmation decides: taken → refunded (D-091); failed → `EscrowFundingFailed`, and this policy then voids the hold.
- No escrow, a declined authorization, or a funded escrow: nothing to do.
Running it twice voids once. A voided or failed void is final; AuthorizePaymentMethod answers 409 `EscrowPayment.Closed`.

**Before a new attempt** (second review): when the customer authorizes again after a failed capture, AuthorizePaymentMethod
first voids the hold of the previous attempt (same key `void-{n}`), records `AuthorizationVoided` for that attempt, and only
then starts attempt n+1, so the customer never has two holds on the card. The aggregate refuses a new attempt while that
hold is not voided (409 `EscrowPayment.PreviousHoldNotReleased`). No answer from the provider: 503, and the customer's retry
uses the same key. A declined void: 409 `PreviousHoldNotReleased` and every Admin is emailed; the customer cannot pay
until the hold is released. A declined authorization holds nothing, so nothing is voided then.
Changed on owner review, 2026-11-19 (was: no void), and on the second review (void before a new attempt).
**⚠ Spec conflict:** the command, the events `AuthorizationVoided` / `AuthorizationVoidFailed` and the policy are not in §7
and §8, and the operation is not in §12 (requested by the owner).
**✅ Approved by owner, 2026-11-19** (third review), including that a declined void before a new attempt blocks the
customer rather than letting a second hold happen. The `Authorizing` case is now D-094.

**D-084 · 2026-11-19 · `IPaymentGateway` has only the operations in use**
Reason: same reasoning as D-025. Phase 3a has Authorize, Capture, VoidAuthorization (D-083), Refund (D-091) and
GetOperationStatus (D-092); payout comes with Phase 3b and split with Phase 4, next to the rows that call them.
Status: Phase 3b added `PayoutAsync` (D-101).

**D-085 · 2026-11-19 · Timer jobs are scheduled on the next whole second**
Reason: bug found by running the real app with Hangfire. Hangfire drops the fraction of a schedule time, so a job could run
up to a second before its deadline; the command then saw "not due yet" and did nothing, and no later run followed. In a test
with 25 unpaid hires, CancelHire jobs succeeded and no hire was cancelled; after the fix all 25 were cancelled. P4 and P6
from Phase 2 had the same weakness. `HangfireJobScheduler` now rounds every run time up to the next whole second, so timers
can run up to a second late, never early.
**✅ Approved by owner, 2026-11-19.**

## Phase 3a – owner review (2026-11-19)

**D-086 · 2026-11-19 · A capture with no answer waits for confirmation; the gateway is asked in the background**
Reason (owner decision on the second review; replaces "lock the payment until an Admin checks it"). After the retries of
D-073 run out the escrow moves to the new status `AwaitingConfirmation` (event `EscrowAwaitingConfirmation`,
`ConfirmationStartedAtUtc`). Every hour (D-093) the System command `ConfirmEscrowCapture` asks the gateway about the
capture's own idempotency key (`GetOperationStatusAsync`, D-092):
- **Succeeded, contract still `AwaitingPayment`:** the escrow becomes `Funded` and raises `EscrowFunded`, so
  MarkContractFunded and the emails follow as usual. This also works after the payment window, before the deadline.
- **Succeeded, hire already cancelled:** the escrow becomes `Refunding` and the money is returned automatically (D-091).
- **Failed:** `EscrowFundingFailed`; the payment is unlocked. If the hire is still active and the window open, the customer
  can pay again (after the old hold is voided, D-083). If the window has already ended, `RecheckHireAfterPaymentChangePolicy`
  sends CancelHire and the hire is cancelled at once (the normal P10 result). If the hire is already cancelled,
  `VoidAuthorizationPolicy` releases the hold.
- **Unknown:** ask again next hour. After `Marketplace:PaymentConfirmationMaxDuration` (3 days) counted from
  `ConfirmationStartedAtUtc`, `NeedsAdmin` is set, `EscrowConfirmationTimedOut` emails every Admin, and the checks stop.
The checks go on after the hire is cancelled. While the escrow waits, a new attempt is refused with 409
`EscrowPayment.PaymentBeingConfirmed` (a new key could charge a second time).
**Confirmation deadline** = ScheduledDate − `Marketplace:PaymentConfirmationCutoff` (6 hours). When the escrow starts
waiting, `RecheckHireAfterPaymentChangePolicy` sends CancelHire, which schedules itself for the deadline; P10 at the end of
the window does the same. Before the deadline CancelHire never cancels while the escrow waits. At the deadline, if it still
waits, the hire is cancelled with `HireCancelled(PaymentUnconfirmed = true)`, even when the payment window is not over yet
(a job tomorrow), and both sides are emailed that the job will not happen because the payment could not be confirmed.
CancelHire and the confirmation result run under the contract's payment lock (D-074), so a confirmation can never fund a
hire that was cancelled at the same moment.
Migration `Phase3aPaymentConfirmation` moves escrows failed under the previous rule into `AwaitingConfirmation`.
**⚠ Spec conflict:** the status, the command, the events `EscrowAwaitingConfirmation` / `EscrowConfirmationTimedOut`, the
`PaymentUnconfirmed` flag, the policy and both settings are not in §7, §8 and §10 (requested by the owner).
**✅ Approved by owner, 2026-11-19** (third review), including that a failure confirmed after the payment window has ended
cancels the hire at once instead of giving the customer more time to pay (the window rule of row 2.1 is kept).

**D-087 · 2026-11-19 · Daily payment reconciliation**
Reason (owner request). A Hangfire recurring job (`payment-reconciliation`) sends the System command
`ReconcileEscrowFunding` every day at 03:00 UTC (`Payments:Reconciliation:Cron`). It reports, in one email to every Admin:
- a `Funded` contract whose escrow is missing, not `Funded`, or not the contract price;
- a `Funded` escrow whose contract is not `Funded`, if it was funded more than `Payments:Reconciliation:GracePeriod`
  (1 hour) ago, so the few seconds the outbox needs are not a false alarm;
- a capture, void or refund (D-091) still in progress with no change for the grace period (its retry job was lost).
It changes no state. Phase 3b must extend the pairs when contracts and escrow get later states (work started, released).
Status: **extended in Phase 3b**, see D-105.
Checked by an integration test and once in the real app with Hangfire (a tampered contract was reported within a minute).
**⚠ Spec conflict:** the job, the command and both settings are not in the spec (requested by the owner).
**✅ Approved by owner, 2026-11-19.**

**D-088 · 2026-11-19 · Admin alerts are emails to every Admin account**
Reason: the owner asked to "notify Admin"; there are no Admin payment endpoints until Phase 4. `INotificationService` gains
`NotifyAdminsOfPaymentProblemsAsync`, which emails every account with the Admin role ("TaskMarket: Payment needs
attention"), listing kind, contract id, escrow id and a short text (at most 100 lines per email). Payment method tokens and
gateway references are never included. Sent for: a capture still unconfirmed after 3 days (D-086), a failed void (D-083),
a failed refund (D-091), a refused MarkContractFunded (D-079) and reconciliation findings (D-087). Delivery is
at-least-once (D-046). An Admin list or dashboard comes with Phase 4.
**✅ Approved by owner, 2026-11-19.**

**D-089 · 2026-11-19 · EscrowPayment is the only source of truth for money**
Reason (owner decision). `JobContract.Funded` is a copy for workflow decisions only:
- Only the EscrowFunded policy can set it (D-079); no API endpoint can.
- MarkContractFunded checks that the escrow belongs to the contract and that the captured amount equals the contract price,
  otherwise it refuses and alerts the Admins.
- The daily reconciliation (D-087) checks both directions and alerts the Admins on any mismatch.
- Every decision that moves or protects money reads EscrowPayment: CancelHire, ConfirmEscrowCapture and RefundEscrowInFull
  already do (D-079, D-086, D-091). **In Phase 3b,
  releasing escrow and paying out (and in Phase 4, refunding and splitting) must check the EscrowPayment state, never the
  JobContract state.**

**D-090 · 2026-11-19 · FakePaymentGateway outcome `SucceedButResponseLost`**
Reason: needed to prove that a lost response never charges twice (owner request). The fake carries out the operation and
remembers its result, but answers "Unavailable". A retry with the same key gets the stored success; a new key would be
applied again. `FakePaymentGateway.Applied` lists the operations that actually moved money, once per key.

**D-091 · 2026-11-19 · A capture confirmed after its hire was cancelled is refunded with RefundEscrowInFull (row 2.8)**
Reason (owner decision). `ConfirmEscrowCapture` moves the escrow to `Refunding` (no `EscrowFunded`, so the cancelled
contract is not marked funded and nobody is told "payment received") and schedules the System command
`RefundEscrowInFull`, the name of row 2.8. It calls `IPaymentGateway.RefundAsync` with key `{EscrowPaymentId}:refund-{n}`:
success → `Refunded`, event `EscrowRefunded` (the §7 event), the customer is emailed; declined, or no answer within
`PaymentMaxRetries` (same key) → `RefundFailed`, `NeedsAdmin`, event `EscrowRefundFailed`, every Admin is emailed. Running it
twice refunds once. The fake refund outcome is configurable (`Payments:Fake:RefundOutcome`). The daily reconciliation also
reports a refund stuck in progress (D-087).
**⚠ Spec conflict:** row 2.8 belongs to Phase 4 (§13); only this trigger is built now, the P14/P17 triggers come in Phase 4.
`EscrowRefundFailed` is not in §7.

**D-092 · 2026-11-19 · `IPaymentGateway.GetOperationStatusAsync(idempotencyKey)`**
Reason (owner decision). Returns `Succeeded` (with the provider's reference), `Failed` (with a code) or `Unknown`. It asks
about an operation without repeating it. `FakePaymentGateway` answers from what it remembers: a key it carried out →
Succeeded, a declined key or a key it never received → Failed (`fake_not_found`), and Unknown for every key while
`Payments:Fake:StatusLookupDown` is true ("gateway down"). New fake outcome `SucceedButNeverAnswer`: the operation is
carried out but no call with that key ever answers, so only the status lookup reveals it.
**⚠ Spec conflict:** the operation is not in §12 (requested by the owner).
"Never received → Failed" is right for the fake; a real adapter (Phase 5) must answer Failed only when the provider is sure
no money moved, and Unknown otherwise.
**✅ Approved by owner, 2026-11-19** (third review).

**D-093 · 2026-11-19 · Hourly payment-confirmation job and its settings**
Reason (owner decision: "every hour", 6 hours, 3 days, all in config). Hangfire recurring job `payment-confirmation`
(`Payments:Confirmation:Cron`, default `0 * * * *`, UTC) sends `ConfirmEscrowCapture` for every escrow in
`AwaitingConfirmation`, and `ConfirmEscrowAuthorization` for every unconfirmed authorization (D-094), without `NeedsAdmin`,
each in its own scope so one failure does not stop the others; the next run is the retry. `Marketplace:PaymentConfirmationCutoff` = 6 hours, `Marketplace:PaymentConfirmationMaxDuration` = 3 days.
Checked by integration tests and once in the real app with Hangfire (a capture that never answered was funded by the job).
**⚠ Spec conflict:** the job and the settings are not in §10 (requested by the owner).

**D-094 · 2026-11-19 · An authorization that never answered is confirmed like a capture**
Reason (owner decision on the third review; closes the open `Authorizing` case of D-083). When AuthorizePaymentMethod gets
no answer it still returns 503, but the attempt now waits for confirmation: it stays `Authorizing` with
`ConfirmationStartedAtUtc` set and raises `EscrowAwaitingConfirmation`, so the same deadlines as D-086 apply. Both the
customer's retry and the hourly job (D-093) ask `GetOperationStatusAsync` about the authorization's own key
(`{EscrowPaymentId}:authorize-{n}`):
- **Succeeded:** the hold is not used. The attempt fails (`PaymentAuthorizationFailed`, code `authorization_confirmed_late`)
  and its hold is voided before any new attempt (D-083): the retry voids it and then starts attempt n+1; the job voids it at
  once. If that void gets no answer, the next attempt or the cancellation voids it with the same key; if it is declined, the
  Admins are emailed.
- **Failed:** the attempt fails (`PaymentAuthorizationFailed`) and a new attempt may start.
- **Unknown:** the retry answers 503 and starts nothing; the job asks again next hour.
Same deadlines as D-086: before the confirmation deadline the hire is not cancelled; at the deadline it is cancelled with
`PaymentUnconfirmed` (both sides emailed); the job keeps asking after that and voids a hold it finds; after
`PaymentConfirmationMaxDuration` (3 days) `NeedsAdmin` is set and `EscrowConfirmationTimedOut` emails the Admins. When the job
finds the result (`PaymentAuthorizationFailed` with `ConfirmedLater`), the customer is emailed to pay again, and
`RecheckHireAfterPaymentChangePolicy` cancels the hire at once if the payment window has already ended (approved D-086 rule).
A plain `Authorizing` without `ConfirmationStartedAtUtc` is a call still in flight; the customer's retry resumes it with the
same key as before. If it is still in flight after `Payments:Reconciliation:GracePeriod` (1 hour, for example after a
crash), the job marks it as waiting for confirmation and checks it the same way.
Tests: retry after a granted, a failed and an unknown authorization; gateway down then back; job tomorrow with no answer;
a hold found after cancellation; a failure found after the window; an authorization left in flight.
**⚠ Spec conflict:** the command `ConfirmEscrowAuthorization` and the `ConfirmedLater` flag are not in §7 (requested by the
owner).
**✅ Approved by owner, 2026-11-19** (after the third review).

## Phase 3b – work, approval, release, payout, reviews

Planned in [PHASE-3B-REVIEW.md](PHASE-3B-REVIEW.md), approved by the owner on 2026-11-27 with one change (D-107), and built
the same day. The owner asked for no questions during the build; choices made without asking are marked **Assumption** and
listed in the Phase 3b report. The owner approved every assumption (D-099 to D-108) on 2026-11-28 and merged PR #13.

**D-095 · 2026-11-27 · JobContract statuses WorkStarted, WorkCompleted, WorkApproved**
Reason: §7 names events, not statuses. StartWork: Funded → WorkStarted; CompleteWork: WorkStarted → WorkCompleted;
RequestRevision: WorkCompleted → WorkStarted; ApproveWork and AutoApproveWork: WorkCompleted → WorkApproved, with the flag
`ApprovedAutomatically` telling them apart (one status, two events). StartWork checks the contract's own `Funded` copy (D-079)
and has no time rule, because the spec has none. An approved contract stays active, so its contractor keeps seeing the task's
private details. Errors: `JobContract.NotFunded`, `WorkAlreadyStarted`, `WorkNotStarted`, `WorkNotCompleted` (409) and
`NotContractor` / `NotCustomer` (403).

**D-096 · 2026-11-27 · The auto-approve deadline is stored on the contract**
Reason: P16 schedules one AutoApproveWork per completion, and Hangfire timers are not cancelled (open item from Phase 2). After
a revision the first timer fires while the contract is WorkCompleted again; it must not approve the new completion early.
`AutoApproveAtUtc` = completion + `AutoApproveAfter` is set at every CompleteWork (and carried by `WorkCompleted`), and cleared
on approval and revision; AutoApproveWork does nothing before it (like `PaymentDueAtUtc`, D-076).

**D-097 · 2026-11-27 · RequestRevision has no text; MaxRevisions is read when the request is made**
Reason: §7 gives the command no input; the customer explains the changes in the chat that already exists. The limit is the
configured `MaxRevisions` at the time of the request (not fixed at hire). After the limit the customer can only approve, or
wait for auto-approve (reject and dispute are Phase 4).

**D-098 · 2026-11-27 · ReleaseEscrowFunds checks the contract and the escrow; Released is terminal**
Reason: D-089. The command acts only when the contract is WorkApproved and the escrow belongs to it, is Funded, has no
`NeedsAdmin` and holds exactly the contract price → escrow `Released` (`ReleasedAtUtc`), event `EscrowReleased`. Already
Released: nothing. Anything else: no money moves, every Admin is emailed (`ReleaseRefused`) and the command reports success,
so the outbox does not retry data that will not change (like MarkContractFunded, D-079). Released refuses a new payment
attempt (`EscrowPayment.AlreadyReleased`), a void and a refund. Release makes no gateway call; the payout moves the money.

**D-099 · 2026-11-27 · Payout aggregate and its retries**
Reason: §6 Payout, §9 PayoutMaxRetries, owner rule "same idempotency-key pattern as capture". One Payout per escrow (unique
index on `EscrowPaymentId`), created and saved before the first gateway call. Key `{EscrowPaymentId}:payout-{attempt}`
(D-071 form). No answer → the same `PayoutContractor(EscrowPaymentId, Attempt)` is scheduled again after `PaymentRetryDelay`
with the **same key**. A definite refusal → `ContractorPayoutFailed` (not final) and P20 sends the next attempt with a new
key at once (P20 is not a timer in §8). Both kinds share one counter: at most `PayoutMaxRetries` (3) retries, so at most 4
calls. Then the payout is `Failed` with `NeedsAdmin`, and a final `ContractorPayoutFailed` emails every Admin (`PayoutFailed`,
D-088), saying whether money may have moved. After "no answer" a new key is never started automatically.
**Assumption:** `PayoutMaxRetries` also limits the no-answer retries (the owner's instruction), so a payout gives up after
about 3 minutes of gateway silence, where a capture allows 30 retries (D-073). There is no confirmation job for payouts (owner:
no new big mechanism); the Admin checks the provider.
**✅ Approved by owner, 2026-11-28.**

**D-100 · 2026-11-27 · Platform fee rounding**
Reason: §15 money is decimal(18,2). Fee = round(gross × PlatformFeePercent / 100, 2, half away from zero); net = gross − fee,
so fee + net always equal the released amount. The percent is read when the Payout is created and stored on it
(`decimal(5,2)`), so a later configuration change does not change a payout in progress. Tested: 100.00 → 10.00/90.00,
0.05 → 0.01/0.04, 0.15 → 0.02/0.13, 33.33 → 3.33/30.00, 99.99 at 12.5 % → 12.50/87.49.
**Assumption:** halves are rounded up (in the platform's favour), and the percent is fixed at payout, not at hire.
**✅ Approved by owner, 2026-11-28.**

**D-101 · 2026-11-27 · `IPaymentGateway.PayoutAsync(PayoutRequest(key, netAmount, contractorProfileId))`**
Reason: §12 lists PayoutContractor as a gateway call. The contractor has no payout account yet, so the profile id stands for
the destination until a real provider (Phase 5). `FakePaymentGateway` gets `Payments:Fake:PayoutOutcome` (default `Succeed`;
also `Decline`, `Unavailable`, `SucceedButResponseLost`, `SucceedButNeverAnswer`), operation name `payout`.
**✅ Approved by owner, 2026-11-28.**

**D-102 · 2026-11-27 · Review rules**
Reason: §9 "only after EscrowReleased", owner "only after the work is approved". A review needs both: contract WorkApproved
**and** escrow Released (read from EscrowPayment, D-089). One per side per contract: checked first (409
`Review.AlreadyReviewed`) and by a unique index (`JobContractId`, `Side`), so requests at the same moment give one 200 and
409s (D-043). Only the customer reviews the contractor and only the contractor the customer. Rating 1–5 (400 otherwise);
optional comment, trimmed, max 1000 characters. Routes `POST /api/job-contracts/{id}/review-contractor` (Customer) and
`/review-customer` (Contractor).
**Assumption:** comment max 1000 characters; reviews cannot be changed or deleted.
**✅ Approved by owner, 2026-11-28.**

**D-103 · 2026-11-27 · Rating, review count and past jobs are computed in the read model**
Reason: closes D-048 with nothing to keep in sync. Rating = average of the customers' ratings of the contractor (2 decimals,
half away from zero), null without reviews; review count = number of those reviews; past jobs = the contractor's WorkApproved
contracts with the task title and approval time, newest first, at most 20. Shown in "Available contractors" and "Contractor
public profile". Index `IX_Reviews_ContractorProfileId_Side` (includes Rating).
**Assumption:** the customer's rating (reviews written by contractors) is stored and shown on the contract, but not in any
list, because §11 has no read model for it. Past jobs are limited to 20.
**✅ Approved by owner, 2026-11-28.**

**D-104 · 2026-11-27 · MarkContractFunded does nothing once the contract is past Funded**
Reason: a repeated or late EscrowFunded (outbox retry) after StartWork used to look like "not AwaitingPayment" and would have
emailed the Admins by mistake. `JobContract.MarkFunded` now succeeds without change for Funded, WorkStarted, WorkCompleted and
WorkApproved.
**✅ Approved by owner, 2026-11-28.**

**D-105 · 2026-11-27 · Daily reconciliation extended to the Phase 3b states**
Reason: D-087. Reported to the Admins: a Funded / WorkStarted / WorkCompleted contract without a Funded escrow of the price; a
WorkApproved contract without a Released escrow of the price (a Funded one only after the grace period); a Funded escrow
whose contract is not funded or approved; a Released escrow whose contract is not WorkApproved; a Released escrow without a
payout of its amount after the grace period; a payout `Paying` or `Declined` with no change for the grace period.
**✅ Approved by owner, 2026-11-28.**

**D-106 · 2026-11-27 · Work and payout emails**
Reason: §12 asks for notices on completion. WorkStarted → customer; WorkCompleted → customer, with the auto-approve time;
RevisionRequested → contractor; WorkApproved / WorkAutoApproved → contractor; ContractorPaidOut → contractor (net and fee,
read from the Payout); a final ContractorPayoutFailed → every Admin (D-088). Delivery is at-least-once (D-046).
**✅ Approved by owner, 2026-11-28.**

**D-107 · 2026-11-27 · Task status Completed**
Reason: owner decision on the review document. `TaskItemStatus.Completed` (terminal, `CompletedAtUtc`).
`MarkTaskCompletedPolicy` listens to WorkApproved and WorkAutoApproved and sends the System command
`MarkTaskCompleted(TaskId, JobContractId)` → event `TaskCompleted`. The command does nothing when the task is already
Completed or not Assigned to that contract, or when that contract is not WorkApproved (it reads the contract, as
ReturnTaskToDraft does). A Completed task cannot be published, offered, cancelled, hired or returned to draft (the existing
status checks refuse it).
**⚠ Spec conflict:** the status, the command, the event and the policy are not in §7 and §8 (requested by the owner).
**✅ Approved by owner, 2026-11-28.**

**D-108 · 2026-11-27 · Contract read model for Phase 3b**
Reason: §11 "Contract status, scheduled date, escrow state" is used before StartWork and ApproveWork. `JobContractDto` gains the
work times, `autoApproveAtUtc`, `revisionCount`, `approvedAtUtc`, `approvedAutomatically`, `reviews` (both sides, seen by both)
and `payout` (status, gross, fee percent, fee, net, attempt, paid time). The payout is shown to the contractor only: the fee is
the contractor's business. The contractor now sees the escrow as `Pending`, `Funded` or `Released` (D-080).
**✅ Approved by owner, 2026-11-28.**

## Phase 4 – Admin payment tools, cancellation, no-show, rejection, dispute, penalties

Planned in [PHASE-4-REVIEW.md](PHASE-4-REVIEW.md), approved by the owner on 2026-11-29 with the owner's nine rules, three planning
answers and one addition (the StartWork reminder in D-114), and the two assumptions in D-122 and D-123. Built as three PRs: 4a,
4b, 4c. The owner asked for no questions during the build; choices made without asking are marked **Assumption** and listed in
the Phase 4 report. The owner merged PR #15, #16 and #17 and approved every Phase 4 decision and assumption (D-109 to D-127) on
2026-11-29.

**D-109 · 2026-11-29 · Admin payment issues list (4a)**
Reason: §11 "Payouts needing Admin" and the open items of D-086, D-088, D-094 and D-099. `GET /api/admin/payment-issues` (Admin
role) lists every escrow payment with `NeedsAdmin` (an authorization or capture still unknown after
`PaymentConfirmationMaxDuration`, a `VoidFailed`, a `RefundFailed`) and every payout `Failed` with `NeedsAdmin`, newest change
first, paged. Each item names the stuck operation (Authorize, Capture, Void, Refund, Payout). Details:
`GET /api/admin/escrow-payments/{id}` and `GET /api/admin/payouts/{id}` show amounts, status, the provider's references (the
parties never see them, D-080), every gateway call with its key, the last answer and every Admin action.
**✅ Approved by owner, 2026-11-29.**

**D-110 · 2026-11-29 · Payment audit log**
Reason: the owner asked for "every attempt, idempotency keys, last gateway answer" and "every Admin action with who and when".
Table `PaymentAuditEntries` (append-only, no foreign keys): kind (GatewayCall, StatusCheck, AdminCheck, AdminRecordedResult),
operation, key, outcome, reference, failure code, Admin account id, note, time. `PaymentGatewayCaller` writes a row for every
gateway call and every automatic status lookup. Payment method tokens are never stored (D-078).
**Assumption (changed from the review document):** a gateway call is written **at once, in its own small save** (own DbContext),
not in the transaction of its result, so a call is recorded even when saving its result fails later, and the write never waits
for a lock the caller holds. A failed audit write is logged and does not stop the payment flow. Admin actions are saved in the
same transaction as the change they make.
**✅ Approved by owner, 2026-11-29.**

**D-111 · 2026-11-29 · "Check the gateway again now"**
Reason: owner request. `POST /api/admin/escrow-payments/{id}/check-gateway` and `/api/admin/payouts/{id}/check-gateway` ask
`GetOperationStatusAsync` about the stuck operation's own key, save the answer with the Admin's id (AdminCheck) and return it.
They change no money state: the Admin decides and records the result. Only while the item needs an Admin (otherwise 409
`EscrowPayment.NotWaitingForAdmin` / `Payout.NotWaitingForAdmin`).
**✅ Approved by owner, 2026-11-29.**

**D-112 · 2026-11-29 · "Record the result I confirmed with the provider"**
Reason: owner request. `POST /api/admin/escrow-payments/{id}/record-result` and `/api/admin/payouts/{id}/record-result`, body
`result` (`Succeeded` | `DidNotHappen`), `providerReference` (required for Succeeded), `note` (required, max 1000). Only while the
item needs an Admin; NeedsAdmin is then cleared.
- **Succeeded** runs the normal success step with no gateway call: capture → `Funded` (MarkContractFunded follows), or
  `Refunding` + RefundEscrowInFull when the hire was cancelled meanwhile (under the payment lock, D-074); authorization → the
  hold is not used and is voided before a new attempt (D-094, D-083; voided at once when the hire is cancelled); void →
  `Voided`; refund → `Refunded`; payout → `PaidOut` (PlatformFeeDeducted + ContractorPaidOut).
- **DidNotHappen** runs the normal failure step: capture → `FundingFailed`; authorization → `AuthorizationFailed` (the customer
  may pay again with a new attempt; after the payment window the hire is cancelled, D-086 rule). A failed void or refund
  starts once more with a **new key** `void-{a}-{n}` / `refund-{a}-{n}` (`VoidAttempt`, `RefundAttempt`, n ≥ 2); a payout
  starts attempt + 1 with a fresh retry budget. This is the only way these keys change.
A second result at the same moment fails on the rowversion (409); a later one gets 409 NotWaitingForAdmin. Migration
`Phase4aAdminPaymentTools` adds the audit table and the two counters (existing payments start at 1, so their keys are unchanged).
**✅ Approved by owner, 2026-11-29.**

**D-113 · 2026-11-29 · Cancellation after funding (owner rule 9; 4b)**
Reason: owner rule 9, spec rows 2.4, 2.5, 2.7 and §9. `POST /api/job-contracts/{id}/cancel` (Customer, 2.4 CancelTask) and
`/withdraw` (Contractor, 2.5 WithdrawFromTask): only while the contract is `Funded`. After StartWork → 409
`JobContract.WorkAlreadyStarted`; before funding or after the end → 409 `JobContract.CannotCancel`. A cancel and a StartWork at
the same moment are ordered by the contract's rowversion (one gets 409 `Concurrency.Conflict`).
- Customer: `CancelledByCustomer`, event `TaskCancelledByCustomer` → P13 `RefundEscrowMinusCancellationFee`. Free when
  ScheduledDate − cancel time ≥ `CancellationFreeBefore` (exactly 24 h before is free), otherwise fee = `CancellationFeePercent`
  of the escrow, rounded like D-100. The cancel time is stored on the contract (`CancelledAtUtc`), so a refund that runs late
  still uses it. Refund = amount − fee; fee + refund = amount.
- Contractor: `CancelledByContractor`, event `TaskCancelledByContractor` → P14 full refund (and the penalty, 4c).
**⚠ Spec conflict:** §9 allows CancelTask / WithdrawFromTask until WorkCompleted; owner rule 9 refuses them once work started.
**Assumption:** the cancellation fee is paid to the contractor as a normal Payout, so the platform fee (D-100) is taken from it
(§15: the fee comes from the contractor's share). A free cancellation is a plain full refund (only `EscrowRefunded`). A fee of
100 % refunds nothing and needs no gateway call. Before funding there is no cancel endpoint; an unpaid hire ends with P10.
**✅ Approved by owner, 2026-11-29.**

**D-114 · 2026-11-29 · No-show only by the P12 timer; StartWork reminder (owner rule 3 + addition; 4b)**
Reason: owner rule 3 and §9. `MarkContractFunded` stores `NoShowAtUtc` = max(ScheduledDate, funded time) + `NoShowGracePeriod`
and puts it, with the ScheduledDate, in `ContractMarkedFunded`. P12 (`MarkContractorNoShowPolicy`) schedules the System command
`MarkContractorNoShow` at `NoShowAtUtc`; it does nothing unless the contract is still `Funded` and the time has come (D-041). No
endpoint: the customer cannot report a no-show; once StartWork was pressed only reject / dispute (4c) remain.
Owner addition: the same policy schedules System `RemindContractorToStartWork` at the ScheduledDate (at once when the money
arrived later); it emails the contractor "Please start the work" with the no-show time, only while still `Funded` and once
(`StartWorkReminderSentAtUtc`, event `StartWorkReminderDue`).
**⚠ Spec conflict (possible):** §8 says P12 listens to EscrowFunded. It listens to `ContractMarkedFunded` (the contract's own
copy, D-079), so the timer can never meet a contract whose Funded copy is not written yet.
**Assumption:** a contract funded after its date gets the full grace period from the funding time. The reminder command and
event are not in §7 (owner addition). Contracts funded before migration `Phase4bCancellationNoShow` have no no-show timer.
**✅ Approved by owner, 2026-11-29.**

**D-115 · 2026-11-29 · CustomerWallet and the no-show credit (owner choice; 4b)**
Reason: row 2.10, P15, §9, §11, planning answer "issue and show only". New aggregate `CustomerWallet` (one per customer, unique
index, rowversion) with `DiscountCredit` rows (unique per contract). P15 on `ContractorNoShow` → System `IssueDiscountCredit`
→ `DiscountCreditIssued`, `NoShowDiscountCreditAmount` (50). It acts only for a contract marked `ContractorNoShow` of that
customer; a second run for the same contract adds nothing; an amount of 0 gives no credit. Read model
`GET /api/wallet/me` (Customer): balance and credits. The customer is emailed.
**Open item:** spending the credit on a payment (§9 "can be applied to the next payment") is not built (owner choice).
**✅ Approved by owner, 2026-11-29.**

**D-116 · 2026-11-29 · Closed tasks and RepostTask to Draft (owner choice; 4b)**
Reason: owner rule 5 and planning answer. New task status `Closed` (`ClosedAtUtc`). System `CloseTask(TaskId, JobContractId)`
(2.11) → `TaskClosed`; it acts only when that contract is the task's and has ended without approved work (it reads the
contract, like MarkTaskCompleted). P22 (`CloseTaskPolicy`) sends it on `TaskCancelledByContractor` and `ContractorNoShow`
(spec), and also on `TaskCancelledByCustomer`; 4c adds the rejection that stands, the ruling for the customer and the split.
`POST /api/tasks/{id}/repost` (2.12 RepostTask, the task's customer) moves a `Closed` task back to `Draft` → `TaskReposted`;
the customer updates the date and publishes or sends a direct offer as usual (409 `Task.NotClosed` otherwise).
**⚠ Spec conflict:** 2.12 says RepostTask raises TaskPublished; P22 lists only contractor cancel and no-show.
**Assumption:** a cancellation by the customer also closes the task (the customer may repost it later).
**✅ Approved by owner, 2026-11-29.**

**D-117 · 2026-11-29 · JobContract statuses of Phase 4**
Reason: §7 names events, not statuses. 4b: `CancelledByCustomer`, `CancelledByContractor`, `ContractorNoShow` (terminal). These
and `HireCancelled` are the "ended" statuses (`JobContract.EndedStatuses`): an ended contract is not active, so its contractor
no longer sees the task's address and phone (D-075), and a later hire of the reposted task is allowed. `MarkContractFunded`
now does nothing for any contract that was funded before (also once it ended; extends D-104). 4c adds `WorkRejected`, `Disputed`,
`DisputeResolved` (with `DisputeOutcome`) and `CancelledForSuspension`; `WorkRejected`, `DisputeResolved` and
`CancelledForSuspension` are ended statuses too, while `Disputed` is active until the ruling.
**✅ Approved by owner, 2026-11-29.**

**D-118 · 2026-11-29 · Refund kinds; PartiallyRefunded; the contractor's part is paid out (4b)**
Reason: rows 2.7, 2.8 and D-089. `EscrowPayment` stores `RefundKind` (Full, MinusCancellationFee), `RefundAmount` and
`ContractorShareAmount` when a refund starts (refund + share = amount). New terminal status `PartiallyRefunded`, events
`CancellationFeeCharged` + `EscrowPartiallyRefunded` (both, row 2.7). A refund of a funded escrow is started only from `Funded`
without NeedsAdmin, under the contract's payment lock (D-074); anything else → no money moves, Admins emailed
(`RefundRefused`), success (like D-098). `RefundEscrowInFull` has two ways in: for an ended contract (P14) and to continue a
refund in progress (D-091, retries, D-112). Retries, failure and the Admin tools are the same for every refund kind.
P20 also pays out the contractor's part of `EscrowPartiallyRefunded`; PayoutContractor pays out `Released` → amount,
`PartiallyRefunded` → contractor's part, nothing else.
**⚠ Spec conflict (possible):** P20 in §8 lists EscrowReleased and EscrowSplit only.
**Assumption:** the contractor's contract view now shows the escrow as `Refunded` or `PartiallyRefunded` (with his part), not
only `Pending` / `Funded` / `Released` (D-080, D-108); the customer's refund amount stays hidden from him.
**✅ Approved by owner, 2026-11-29.**

**D-119 · 2026-11-29 · A rejection without a dispute stands (owner rule 1; 4c)**
Reason: owner rule 1, row 2.18, P17. `POST /api/job-contracts/{id}/reject-work` (Customer, only WorkCompleted) → `WorkRejected`,
`DisputeWindowEndsAtUtc` = rejection + `DisputeWindowAfterRejection` (48 h), event `WorkRejected`; the contractor is emailed the
deadline. P17 (`RefundAfterRejectionPolicy`) schedules `RefundEscrowInFull` for the window end, and P22 schedules `CloseTask` for
the same time. Both re-check: only when the contract is still `WorkRejected` (no dispute) and the window has ended does the
customer get a full refund and the task close. No penalty: the contractor had the chance to dispute.
**✅ Approved by owner, 2026-11-29.**

**D-120 · 2026-11-29 · RejectWork stops the auto-approve timer (owner rule 2; 4c)**
Reason: owner rule 2. `RejectWork` moves the contract to `WorkRejected` and clears `AutoApproveAtUtc`, so AutoApproveWork does
nothing when the old P16 timer fires (D-096). A rejection and the timer at the same moment are ordered by the contract's
rowversion: exactly one of them wins.
**✅ Approved by owner, 2026-11-29.**

**D-121 · 2026-11-29 · Disputes: both sides, one per contract, text and links (owner rule 4; 4c)**
Reason: owner rule 4, rows 2.19 and 2.21, §9. `POST /api/job-contracts/{id}/dispute` (the customer or the contractor of the
contract) with `text` and `evidenceUrls` → new aggregate `DisputeTicket` (`DisputeRaised`), allowed from `WorkCompleted`, or from
`WorkRejected` before the window ends (409 `JobContract.DisputeWindowClosed` after it). One dispute per contract ever: a check and
a unique index (two at the same moment → one 200, one 409), also after the ruling (409 `Dispute.AlreadyExists`).
Evidence: text (max 2000 characters) and up to 10 http(s) URLs, no uploads; either side adds more while it is open
(`POST /api/disputes/{id}/evidence`, event `DisputeEvidenceAdded`). The parties read it at `GET /api/disputes/{id}`; the Admin
reads disputes (open by default), the evidence and the parties' chat (`GET /api/admin/disputes`, `/{id}`, `/{id}/chat`).
RaiseDispute marks the contract `Disputed` (event `ContractMarkedDisputed`) in the same transaction, under the contract's
payment lock, so approval, auto-approve and the P17 refund see it at once. P18 then sends `FreezeEscrow` (escrow `Frozen`,
`EscrowFrozen`; refused → Admins emailed, `FreezeRefused`) and `MarkContractDisputed`, which does nothing. While Frozen, release
and refund are refused unless they come from the ruling (§9).
**⚠ Spec conflict (possible):** the contract change comes from RaiseDispute, not only from P18. AddDisputeEvidence is not in §7.
**Assumption:** a dispute from `WorkCompleted` has no deadline other than the approval or auto-approval; evidence cannot be changed
or removed; the other side and every Admin are emailed when a dispute is raised.
**✅ Approved by owner, 2026-11-29.**

**D-122 · 2026-11-29 · Admin rulings and their money (owner rule 5; 4c)**
Reason: owner rule 5, rows 2.22 and 2.23, P19, P21, §9. `POST /api/admin/disputes/{id}/resolve` (Admin) with `outcome`
(`ForContractor` | `ForCustomer` | `WithSplit`), `contractorPercent` (1–99, only for a split) and a required `note`. The ticket
raises the §7 event; the contract becomes `DisputeResolved` with its `DisputeOutcome` in the same transaction (no event of its
own, like D-035). Two Admins at the same moment: the rowversion lets one win (409 for the other).
- For the contractor: P19 releases (also from Frozen) → payout (P20) → task Completed (MarkTaskCompleted).
- For the customer: P14 full refund and a penalty (`LostDispute`), P22 task Closed; the customer may repost it (D-116).
- Split: P21 `SplitEscrowFunds`: contractor part = round(amount × percent / 100, 2, half away from zero), customer part = amount
  − contractor part (they always add up); the customer part is refunded (`RefundKind.Split`), then `EscrowSplit` and P20 pays the
  contractor part, with the platform fee (D-100) taken from that part only. A part of 0.00 skips its call. No penalty; P22
  closes the task.
- A ruling before FreezeEscrow ran still moves the money (the commands accept Funded or Frozen); the late FreezeEscrow does
  nothing because the dispute is no longer open.
**✅ Assumption approved by owner, 2026-11-29:** no reviews after a dispute (D-102 unchanged).
**Assumption:** after a split the task is Closed, so the customer may repost the rest of the work.
**✅ Approved by owner, 2026-11-29.**

**D-123 · 2026-11-29 · Penalties, one per contract (owner rule 6; 4c)**
Reason: owner rule 6, row 2.9, §9. P14 sends System `PenalizeContractor(ContractorProfileId, JobContractId)` on
`TaskCancelledByContractor`, `ContractorNoShow` and `DisputeResolvedForCustomer`; it reads the contract and penalizes only those
causes. `ContractorProfile` keeps `PenaltyCount` (never reset) and `ContractorPenalty` rows (number, level, reason, fine) with a
unique index on `JobContractId`: the same contract never gives two penalties, also with outbox duplicates. `ContractorProfiles`
now has a rowversion, so two penalties of one contractor at the same moment are counted one after the other. Ladder from
`Marketplace:PenaltyLadder`: 1 → `ContractorWarned`, 2–5 → `ContractorFined` (`ContractorFineAmount`), 6 → `ContractorSuspended`.
The contractor is emailed each step.
**✅ Assumption approved by owner, 2026-11-29:** a penalty after a lifted suspension (7th and later) suspends again.
**Assumption:** with another ladder, a count between FineTo and SuspensionAt is a fine.
**✅ Approved by owner, 2026-11-29.**

**D-124 · 2026-11-29 · Fines are taken from the next payouts (owner rule 7; 4c)**
Reason: owner rule 7. New Finance aggregate `ContractorFine` (one per contract, unique index): `ContractorFined` →
`OpenContractorFinePolicy` → System `OpenContractorFine` → `ContractorFineOpened`. When a Payout is created (first attempt), under a
per-contractor lock (`PaymentLocks.ForContractorFines`) and in the same transaction, the open fines are taken oldest first from
what is left after the platform fee (`Payout.FineDeducted`, `ContractorFineCollected`); fee + fines + net = gross and the net never
goes below 0. A payout left at 0 is paid out with no gateway call. The open amount shows on `GET /api/contractor-profiles/me`
(`openFineAmount`, with `penaltyCount`, `lastPenaltyLevel`, `isSuspended`); the payout email names the fine taken.
**⚠ Spec conflict:** the aggregate, the command and the events are not in §6 and §7 (owner rule).
**Assumption:** a fine taken from a payout that later fails for good stays paid (the platform kept the money); the Admin settles
the payout with the 4a tools. A fine of 0 is not opened.
**✅ Approved by owner, 2026-11-29.**

**D-125 · 2026-11-29 · Suspension keeps the login and blocks only new work (owner rule 8 + planning answer; 4c)**
Reason: owner rule 8 and the planning answer. `account_valid` no longer looks at the suspension (D-011 changed): the contractor
must be able to finish his kept jobs, and his customer side is not affected.
**⚠ Spec conflict:** §2 and §9 say a suspended contractor gets `account_valid = false`.
Blocked while suspended: direct offers to him and bids (`ContractorProfile.NotAvailable`, as before), matching, accepting a direct
offer, counter-offer, bid or counter-bid with him, and paying a hire with him (409 `ContractorProfile.Suspended`).
Sweep: on `ContractorSuspended`, and on every `ContractMarkedFunded` of a suspended contractor (a payment that lands later), System
`CancelContractsForSuspension` cancels each of his `Funded` contracts whose ScheduledDate is later than the suspension time +
`Marketplace:SuspensionKeepWindow` (24 h): `CancelledForSuspension`, `ContractCancelledForSuspension` → full refund, no fee, no
penalty, task back to Draft (ReturnTaskToDraft), both sides emailed (the customer that he can publish it again). Started work and
jobs inside the keep window stay. An Admin can cancel any of his contracts after funding and before approval that is not in a
rejection or dispute (`POST /api/admin/job-contracts/{id}/cancel`, same result, `CancelledByAdminAccountId`; 409
`JobContract.ContractorNotSuspended` when the contractor is not suspended). Only an Admin lifts a suspension
(`POST /api/admin/contractor-profiles/{id}/lift-suspension`, `ContractorSuspensionLifted`, emailed; PenaltyCount stays).
**⚠ Spec conflict:** `SuspensionKeepWindow`, the sweep command, the lift command and their events are not in §7 and §10.
**Assumption:** an unpaid hire with a suspended contractor cannot be paid, so P10 cancels it at the end of the payment window as
usual; counter-offers and counter-bids can still be sent, but not accepted.
**✅ Approved by owner, 2026-11-29.**

**D-126 · 2026-11-29 · Phase 4 emails**
Reason: §12 notifications. One method per kind of notice (`NotifyContractNoticeAsync`), at-least-once like D-046.
4b: StartWork reminder (contractor, D-114); customer cancel (both sides), contractor withdrawal (both), no-show (both); partial
refund with the fee (customer); discount credit (customer). The existing refund email now also fits a refund after a
cancellation or no-show. 4c: rejection with the dispute deadline (contractor); dispute raised (the other side and every Admin);
ruling (both sides); warning, fine, suspension and lift (contractor); cancellation for a suspension (both sides); the payout email
names the fines taken.
**✅ Approved by owner, 2026-11-29.**

**D-127 · 2026-11-29 · Daily reconciliation knows the Phase 4 states**
Reason: D-087, D-105. 4b adds, reported to the Admins after the grace period: an ended contract (cancel, no-show) whose escrow
is still `Funded` ("the refund did not start"); a `Refunded` / `PartiallyRefunded` escrow whose contract still runs or is
approved; a `PartiallyRefunded` escrow whose parts do not add up to the amount; a `PartiallyRefunded` escrow without a payout of
the contractor's part. A `Refunding` escrow with no change was already reported (D-087). 4c adds: a `Disputed` contract whose
escrow is neither Funded nor Frozen; a `Frozen` escrow whose contract is not in an open dispute (also "the ruling did not move
the money"); a rejection whose window has ended or a ruling whose escrow is still Funded; a `Split` escrow without a payout of the
contractor part, or whose parts do not add up; a Released escrow is fine for a ruling for the contractor.
**✅ Approved by owner, 2026-11-29.**

**D-128 · 2026-11-29 · Stacked PRs: retarget to `main` before merging**
Reason: PR #16 and #17 were based on `phase-4a` and `phase-4b`. GitHub retargets a PR to `main` only when its base branch is
deleted; the base branches still existed, so #16 merged into `phase-4a` and #17 into `phase-4b`, and `main` got only 4a. PR #18
(`phase-4-main`, made from `phase-4b`, which holds 4a, 4b and 4c) brings 4b and 4c to `main`. From now on: after a base PR is
merged, delete its branch (CLAUDE.md rule) or retarget the next PR to `main` before merging it; the PR description says so.

## CV-ready repository (2026-11-29)

**D-129 · 2026-11-29 · `docker compose up` runs the API in the Development environment**
Reason: owner request (API + SQL Server, migrations applied, Swagger open). Swagger, migrate-on-startup and seeding are
Development-only by design, so the container sets `ASPNETCORE_ENVIRONMENT=Development`; the connection string points to the
`sql` service. Secrets (`MSSQL_SA_PASSWORD`, `JWT_SIGNING_KEY`, `ADMIN_EMAIL`, `ADMIN_PASSWORD`, demo password) come from a
`.env` file that is git-ignored (also `.env.*`); only `.env.example` with placeholders is committed, and compose refuses to start
when a required value is missing. The API waits for a `sqlcmd` health check (password read inside the container, like D-027),
listens on port 8080, runs as the non-root `app` user, and writes emails to a named volume. SQL Server is published on
`127.0.0.1:14333` only, to avoid a clash with a local SQL Server. The Hangfire dashboard keeps its local-requests-only filter,
so it is not reachable from the host through Docker.

**D-130 · 2026-11-29 · Board images in `docs/images`; the legend is kept**
Reason: owner request. `image1/2/3.png` were checked by eye and renamed to `event-storming-phase0-identity.png`,
`event-storming-phase1-discovery.png`, `event-storming-phase2-execution.png`. The fourth image (`image.png`) is the board
legend, not a phase; it is kept as `event-storming-legend.png` and linked from the README.

**D-131 · 2026-11-29 · State diagrams are drawn from the code, not from the board**
Reason: owner request. `docs/STATE-DIAGRAMS.md` follows the status enums and the methods that change them. Where the enum comments
say "Terminal" for `EscrowPayment.VoidFailed` / `RefundFailed`, the diagram shows the Admin path back to `Voiding` / `Refunding`
that D-112 added; `JobContract.WorkRejected` is shown as terminal in practice once its dispute window has passed.

**D-132 · 2026-11-29 · Secret scan of the whole history before the repository goes public**
Reason: owner request. gitleaks 8.30.1 (`gitleaks git --log-opts="--all"`) scanned every commit with changes on every ref: no
leaks. The 13 merge commits and 10 empty local agent-checkpoint commits carry no diff of their own. A manual search of the history
found only placeholders, user-secrets keys and test-fixture passwords (`Passw0rd!` in the integration tests; the Admin password
is generated per run, D-028). `appsettings*.json` hold no secrets (empty connection string in `appsettings.json`, LocalDB with
Windows authentication in `appsettings.Development.json`). A scan of the working folder also flags verification tokens in the
local `.eml` files under `App_Data/`, which is git-ignored and was never committed. No history rewrite needed.
