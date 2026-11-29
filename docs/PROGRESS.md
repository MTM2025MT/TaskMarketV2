# TaskMarket – Progress

Source of truth: [TaskMarket-BUILD-SPEC.md](TaskMarket-BUILD-SPEC.md). Decisions not in the spec: [DECISIONS.md](DECISIONS.md).

_Last updated: 2026-11-29_

## Status

| Phase / task | Status | Commits |
| --- | --- | --- |
| Phase 1 – Skeleton and identity (rows 0.1–0.8, P1, P2) | **Done** | `f11f429`, `d86eb92` (Swagger Authorize button) |
| CI – GitHub Actions, gitleaks, Dependabot | **Done** | `74f5e8b`, `3d41b2a` |
| Dependency updates (Dependabot PRs #1, #4, #3) | **Done** | `afec6ca`, `2345f52`, `2a831a5` |
| Phase 2 – Tasks, offers, bidding, hire (rows 1.1–1.25, P3–P9, owner additions D-051…D-067) | **Done** | PR #5, merge commit `7bca83a` (`3b129ee`, `97e743c`, `3be2fc2`, `1b47b36`, `d431234`, `1d26be6`) |
| Phase 3a – Payment gateway, escrow funding, cancel hire (rows 2.1–2.3, P10, P11; D-069) | **Done.** Owner review 2026-11-19 applied (D-073, D-079, D-083, D-086…D-090) | PR #7, merge commit `858fa3e` (`840b58c`, `5147a0d`, `9528173`, `cb526c2`, `8079338`; review: `6a43900`, `b931871`, `3cee482`, `84e301f`) |
| Phase 3a – second owner review: payment confirmation, automatic refund, void before a new attempt (D-083, D-086, D-091…D-093) | **Done** | PR #9, merge commit `365eeaa` (`506499d`, `3e980b9`, `3fbebfc`, `59f371c`) |
| Phase 3a – third owner review: unanswered authorizations confirmed like captures (D-094); D-083, D-086, D-092 approved | **Done** | PR #10, merge commit `08dc87f` (`0e79443`, `0bfa4a6`, `e349b15`, `7e8ebbf`) |
| Phase 3b – Work, approval, release, payout, reviews (rows 2.13–2.17, 2.24–2.27, P16, P19, P20; D-069, D-095…D-108) | **Done.** Assumptions D-099…D-108 approved 2026-11-28 ([PHASE-3B-REVIEW.md](PHASE-3B-REVIEW.md)) | PR #13, merge commit `f6ee2c7` (`a34c436` review document, `b936e57` build, `12bce7f`) |
| Phase 4a – Admin payment tools (D-109…D-112) | **Done.** Assumptions approved 2026-11-29 ([PHASE-4-REVIEW.md](PHASE-4-REVIEW.md)) | PR #15, merge commit `2401c9e` (`f4e009a` review document, `3fe5232` build) |
| Phase 4b – Cancellation after funding, no-show, credit, close and repost (rows 2.4–2.8, 2.10–2.12, P12–P15, P22; D-113…D-118, D-126, D-127) | **Done.** Assumptions approved 2026-11-29 | PR #16 (merged into `phase-4a`, `c66b204`), brought to `main` by PR #18 (`6e1789b`) |
| Phase 4c – Reject, dispute, rulings, penalties, fines, suspension (rows 2.9, 2.18–2.23, P14, P17–P22; D-119…D-125) | **Done.** Assumptions approved 2026-11-29 | PR #17 (merged into `phase-4b`, `7f52fad`), brought to `main` by PR #18 (`f1b385a`) |
| CV-ready repository: README, board images, Docker, state diagrams, history secret scan (D-129…D-132) | **Done**, waiting for owner review | PR on branch `cv-ready` |
| Phase 5 – Later (real gateway, frontend, SignalR, check-in code) | Not started; first items under "Planned (Phase 5)" | |

Tests: 352 domain + 253 integration, green locally (Phase 4b ended at 310 + 224, Phase 4a at 274 + 205, Phase 3b at 252 + 193, Phase 3a at 203 + 165, Phase 2 at 130 + 73).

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

**Phase 3a** (decisions D-069 … D-085, migration `Phase3aPayments`)
- Domain: `EscrowPayment` (Authorizing → Authorized → Capturing → Funded, with AuthorizationFailed and FundingFailed);
  `JobContract` gains `PaymentDueAtUtc` and `HireCancelled`; `TaskItem` can return to draft for a cancelled contract.
- Application: `IPaymentGateway`; `AuthorizePaymentMethod` (row 2.1); System commands `CaptureEscrowFunds` (2.2) and
  `CancelHire` (2.3); policies P10 `CancelHirePolicy` (timer), P11 `CaptureEscrowFundsPolicy`, P9 on `HireCancelled`;
  contract read model; email on funded, funding failed and hire cancelled.
- Infrastructure: configurable `FakePaymentGateway`, `EscrowPayments` table, per-contract payment lock, read service.
  Timer jobs now run on the next whole second, never before their deadline (D-085; also fixes P4 and P6).
- API: routes below; `Failure` errors map to 503.
- Done for Phase 3a: a hire can be paid into escrow with the fake gateway, and an unpaid hire is cancelled after
  `PaymentWindow` with its task back in draft. Checked by end-to-end tests and once in the real app with Hangfire.

**Phase 3a – owner review** (D-073, D-079, D-083 changed; D-086 … D-090; migration `Phase3aOwnerReview`)
- Unknown capture outcomes: every automatic retry sends the same command with the same idempotency key, at most
  `Marketplace:PaymentMaxRetries` (30) times (what follows was changed by the second review, below). A test proves a
  lost response charges once.
- `JobContract` has its own `Funded` status: `MarkContractFundedPolicy` on `EscrowFunded` → System `MarkContractFunded`,
  which checks the escrow (same contract, funded, amount = price) and otherwise refuses and alerts the Admins (D-079).
  EscrowPayment stays the only source of truth for money (D-089).
- `IPaymentGateway.VoidAuthorizationAsync` (no-op success in the fake); `VoidAuthorizationPolicy` on `HireCancelled` →
  System `VoidAuthorization` releases the hold, or alerts the Admins when it cannot (D-083).
- Admin alerts by email to every Admin account (D-088). Daily `payment-reconciliation` job (System
  `ReconcileEscrowFunding`) reports contract/escrow mismatches and stuck gateway calls (D-087).
- Fake outcome `SucceedButResponseLost` for lost-response tests (D-090).
- Checked once in the real app with Hangfire on a throwaway database: migration applied, both recurring jobs registered,
  a paid contract became `Funded`, an unpaid hire was cancelled, and a tampered contract was reported to the Admin.

**Phase 3a – second owner review** (D-086 replaced, D-083 extended; D-091 … D-093; migration `Phase3aPaymentConfirmation`)
- After the capture retries the escrow waits in `AwaitingConfirmation` instead of being locked for an Admin. The hourly
  `payment-confirmation` job sends System `ConfirmEscrowCapture`, which asks `IPaymentGateway.GetOperationStatusAsync`
  about the capture's own key: taken and hire active → `Funded`; taken but hire cancelled → automatic refund with System
  `RefundEscrowInFull` (row 2.8, built early, D-091); failed → unlocked (or the hire is cancelled if the window is over);
  unknown for 3 days → Admins alerted (D-086, D-092, D-093).
- Confirmation deadline = ScheduledDate − 6 hours: before it the hire is not cancelled while the escrow waits; at it the
  hire is cancelled and both sides are told the job will not happen (also when the job is tomorrow and the window is not
  over yet). `RecheckHireAfterPaymentChangePolicy` schedules this.
- A new payment attempt first voids the previous hold, so the customer never has two holds (D-083).
- Fake gateway: status lookup, `StatusLookupDown` ("gateway down"), `SucceedButNeverAnswer`, configurable refund outcome.
- Tests for every branch, including "gateway down then back" and "job is tomorrow and the gateway never answers".
  Checked once in the real app with Hangfire: a capture that never answered was confirmed by the job and funded.

**Phase 3a – third owner review** (D-094; no migration)
- An authorization that never answers waits for confirmation like a capture. The customer's retry and the hourly job ask
  `GetOperationStatusAsync` about the authorization's key: granted → its hold is voided before a new attempt; not granted →
  a new attempt may start; unknown → 503 for the retry, and the job keeps asking with the same deadline (ScheduledDate − 6 h)
  and 3-day limit. The job (System `ConfirmEscrowAuthorization`) also voids a hold it finds after the hire was cancelled,
  and picks up an authorization left in flight for more than an hour.
- Tests for every branch, including "gateway down then back" and "job is tomorrow and the authorization never answers".

**Phase 3b** (decisions D-095 … D-108, migration `Phase3bWorkAndPayout`; plan and test map in
[PHASE-3B-REVIEW.md](PHASE-3B-REVIEW.md))
- Domain: `JobContract` gets WorkStarted / WorkCompleted / WorkApproved, `AutoApproveAtUtc`, `RevisionCount` and the methods for
  rows 2.13–2.17; `EscrowPayment.Release` → `Released` (terminal); new aggregates `Payout` (fee, attempts, retries, NeedsAdmin)
  and `Review`; `TaskItem` gets `Completed` (D-107). `MarkContractFunded` no longer alerts after work started (D-104).
- Application: user commands StartWork, CompleteWork, ApproveWork, RequestRevision, ReviewContractor, ReviewCustomer; System
  commands AutoApproveWork (2.16), ReleaseEscrowFunds (2.24), PayoutContractor (2.25), MarkTaskCompleted (D-107); policies
  P16 `AutoApproveWorkPolicy` (timer), P19 `ReleaseEscrowFundsPolicy`, P20 `PayoutContractorPolicy`, `MarkTaskCompletedPolicy`;
  `IPaymentGateway.PayoutAsync`; emails for start, completion, revision, approval, payout and final payout failure (D-106).
- Infrastructure: `Payouts` and `Reviews` tables (unique per escrow / per side), fake payout outcome, rating and past jobs in
  the contractor read models (D-103), payout and reviews in the contract read model (D-108), reconciliation pairs for the new
  states (D-105).
- Done for Phase 3 (spec §13): "a task goes from draft to review with no manual database edits, using the fake gateway" is
  the end-to-end test `Done_a_task_goes_from_draft_to_both_reviews_with_no_database_edits`. The real app was started once with
  Hangfire on a throwaway database: every migration applied, the six new routes are in OpenAPI, the dashboard answers. The
  flow itself was not clicked through in the real app (that needs the Admin password from user-secrets).

**Phase 4a** (decisions D-109 … D-112, migration `Phase4aAdminPaymentTools`; plan and test map in
[PHASE-4-REVIEW.md](PHASE-4-REVIEW.md))
- Domain: `EscrowPayment.StuckOperation` / `StuckOperationKey`, `RecordAdminSucceeded` / `RecordAdminDidNotHappen` (with
  `VoidAttempt` and `RefundAttempt` for the new keys `void-{a}-{n}` / `refund-{a}-{n}`); the same two methods on `Payout`;
  `PaymentAuditEntry` (append-only audit row).
- Application: Admin queries `GetPaymentIssues`, `GetEscrowPaymentDetails`, `GetPayoutDetails`; Admin commands
  `CheckEscrowPaymentWithGateway`, `CheckPayoutWithGateway`, `RecordEscrowPaymentResult`, `RecordPayoutResult`; every gateway
  call and status lookup goes through `PaymentGatewayCaller`, which writes the audit row (D-110).
- Infrastructure: `PaymentAuditEntries` table (no foreign keys), `PaymentAuditLog` (own DbContext for immediate writes),
  `AdminPaymentReadService`.
- API: `AdminPaymentsController` (Admin role only).
- Done for 4a: the end-to-end test `Done_4a_a_failed_refund_is_listed_checked_and_refunded_with_a_new_key_after_did_not_happen`.

**Phase 4b** (decisions D-113 … D-118, D-126, D-127 (4b part), migration `Phase4bCancellationNoShow`)
- Domain: `JobContract` gets `CancelledByCustomer`, `CancelledByContractor`, `ContractorNoShow`, `CancelledAtUtc`, `NoShowAtUtc`,
  `StartWorkReminderSentAtUtc` and rows 2.4–2.6 plus the StartWork reminder; `EscrowPayment` gets refund kinds, `RefundAmount`,
  `ContractorShareAmount` and `PartiallyRefunded` (row 2.7); new aggregate `CustomerWallet` with `DiscountCredit` (row 2.10);
  `TaskItem` gets `Closed`, CloseTask (2.11) and RepostTask to Draft (2.12).
- Application: user commands CancelTask, WithdrawFromTask, RepostTask; System commands MarkContractorNoShow,
  RemindContractorToStartWork, RefundEscrowMinusCancellationFee, RefundEscrowInFull for ended contracts, IssueDiscountCredit,
  CloseTask; policies P12 `MarkContractorNoShowPolicy` (timer, on ContractMarkedFunded), P13
  `RefundEscrowMinusCancellationFeePolicy`, P14 `RefundAndPenalizeContractorPolicy` (refund half), P15
  `IssueDiscountCreditPolicy`, P22 `CloseTaskPolicy`; P20 also on `EscrowPartiallyRefunded`; read model `GetMyWallet`; emails
  (D-126); reconciliation for the new states (D-127).
- Infrastructure: `CustomerWallets` and `DiscountCredits` tables (unique per customer / per contract), new columns, ended
  contracts no longer count as active in the task queries.
- API: cancel, withdraw, repost, wallet (routes below).
- Done for 4b: the end-to-end test
  `Done_4b_late_cancel_pays_the_fee_to_the_contractor_and_a_no_show_refunds_credits_closes_and_reposts`.

**Phase 4c** (decisions D-119 … D-125, D-126 and D-127 (4c part), migration `Phase4cDisputesPenalties`)
- Domain: `JobContract` gets `WorkRejected`, `Disputed`, `DisputeResolved` (with `DisputeOutcome`), `CancelledForSuspension` and
  rows 2.18 and 2.21; new aggregate `DisputeTicket` with `DisputeEvidence` (rows 2.19, 2.22); `EscrowPayment` gets `Frozen` and
  `Split` (rows 2.20, 2.23) and moves frozen money only from a ruling; `ContractorProfile` gets `PenaltyCount`,
  `ContractorPenalty` rows, `SuspendedAtUtc`, Penalize (row 2.9) and LiftSuspension; new aggregate `ContractorFine`; `Payout`
  gets `FineDeducted`.
- Application: user commands RejectWork, RaiseDispute, AddDisputeEvidence; Admin commands ResolveDispute, AdminCancelContract,
  LiftContractorSuspension; System commands MarkContractDisputed, FreezeEscrow, SplitEscrowFunds, PenalizeContractor,
  OpenContractorFine, CancelContractsForSuspension; policies P14 (penalty half and DisputeResolvedForCustomer), P17
  `RefundAfterRejectionPolicy` (timer), P18 `FreezeEscrowPolicy`, P19 and MarkTaskCompleted on DisputeResolvedForContractor, P20
  on EscrowSplit, P21 `SplitEscrowFundsPolicy`, P22 on the ruling for the customer, the split and (timer) the rejection,
  `OpenContractorFinePolicy`, `SuspendedContractorPolicy`; payouts take open fines under a per-contractor lock; suspension guards
  on accepting offers and bids and on paying; `account_valid` ignores suspension (D-125); dispute read models; emails (D-126);
  reconciliation for the new states (D-127).
- Infrastructure: `DisputeTickets`, `DisputeEvidence`, `ContractorPenalties`, `ContractorFines` tables (unique per contract),
  rowversion on `ContractorProfiles`, `DisputeReadService`, contract and profile read models extended.
- API: reject-work, dispute, dispute read and evidence, Admin disputes (list, details, chat, resolve), Admin cancel, lift
  suspension (routes below).
- Done for 4c: the end-to-end test `Done_4c_reject_dispute_split_refunds_the_customer_part_and_pays_the_contractor_minus_fee_and_fine`.
- Done for Phase 4 (spec §13 "every arrow on the board has a passing test"): every row 2.4–2.12 and 2.18–2.23 and policies P12–P15,
  P17, P18, P21, P22 have domain row tests, policy tests and flow tests; the map is in [PHASE-4-REVIEW.md](PHASE-4-REVIEW.md).

**CV-ready repository** (decisions D-129 … D-132; no code or migration changes)
- `README.md`: what TaskMarket is, the main flow, "Design: event storming" (big-picture event flow, the three board images,
  link to the interactive Miro board), tech stack and architecture, module and ERD diagrams, JobContract and EscrowPayment
  state diagrams, interesting problems solved, how to run (Docker and LocalDB), tests, links to the docs, Phase 5 plan.
- `docs/images/`: `event-storming-phase0-identity.png`, `event-storming-phase1-discovery.png`,
  `event-storming-phase2-execution.png` and `event-storming-legend.png` (moved from `imagesOftheboard/`, D-130).
- `docs/STATE-DIAGRAMS.md`: one mermaid state diagram per aggregate with a lifecycle (ContractorProfile with suspension, TaskItem,
  DirectOffer, Bid, JobContract, EscrowPayment, Payout, DisputeTicket, ContractorFine), drawn from the code (D-131). Every diagram
  in the README and this file was rendered with mermaid-cli 11.4.2 without errors.
- `Dockerfile` (multi-stage, non-root), `docker-compose.yml` (API + SQL Server 2022 with a health check), `.dockerignore`,
  `.env.example`; `.env` and `.env.*` are git-ignored (D-129). Checked once: `docker compose up --build` applied every migration,
  Swagger answered on `http://localhost:8080/swagger` (71 paths), Admin and demo logins worked, a registration email reached the
  mail volume.
- Secret scan of the whole git history with gitleaks 8.30.1: no leaks (D-132).

**CI** (`.github/workflows/ci.yml`, on push to `main` and every PR)
- Restore → fail on vulnerable NuGet packages (incl. transitive) → Release build with warnings as errors →
  `dotnet format --verify-no-changes` → domain tests → integration tests against a SQL Server 2022 service
  container → TRX results and Cobertura coverage uploaded as artifacts.
- Separate gitleaks secret-scan job. NuGet cache. Older runs on the same ref are cancelled.
- `.github/dependabot.yml`: weekly NuGet and GitHub Actions updates.

## Routes

System commands (SendVerificationToken, ActivateContractor, ExpireDirectOffer, MatchContractors, RejectOtherBids,
CloseBidding, HireContractor, ReturnTaskToDraft, OpenChatChannel, CaptureEscrowFunds, CancelHire, MarkContractFunded,
VoidAuthorization, ReconcileEscrowFunding, ConfirmEscrowCapture, ConfirmEscrowAuthorization, RefundEscrowInFull,
AutoApproveWork, ReleaseEscrowFunds, PayoutContractor, MarkTaskCompleted, MarkContractorNoShow, RemindContractorToStartWork,
RefundEscrowMinusCancellationFee, IssueDiscountCredit, CloseTask, MarkContractDisputed, FreezeEscrow, SplitEscrowFunds,
PenalizeContractor, OpenContractorFine, CancelContractsForSuspension) are never exposed; a test checks that no write route
outside the Admin payment tools (D-112) can fund, release or pay out. List endpoints take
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
| GET | `/api/admin/payment-issues?page=&pageSize=` | Admin | read model "Payouts needing Admin" + escrow payments needing an Admin (D-109) |
| GET | `/api/admin/escrow-payments/{id}` · `/api/admin/payouts/{id}` | Admin | details: amounts, every gateway call with its key, last answer, Admin actions (D-109, D-110) |
| POST | `/api/admin/escrow-payments/{id}/check-gateway` · `/api/admin/payouts/{id}/check-gateway` | Admin | ask the provider now; no state change (D-111) |
| POST | `/api/admin/escrow-payments/{id}/record-result` · `/api/admin/payouts/{id}/record-result` | Admin | body `result` (Succeeded | DidNotHappen), `providerReference`, `note` (D-112) |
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
| POST | `/api/job-contracts/{id}/authorize-payment` | Customer (of the contract) | 2.1 AuthorizePaymentMethod; body `paymentMethodToken`; 200, 409 if declined, 503 if the provider gave no result |
| GET | `/api/job-contracts/{id}` | customer or contractor of the contract | read model "Contract status, scheduled date, escrow state": status, work times, revision count, escrow, reviews; payout for the contractor only (D-108) |
| POST | `/api/job-contracts/{id}/start-work` | Contractor (of the contract) | 2.13 StartWork; 204, 409 `JobContract.NotFunded` |
| POST | `/api/job-contracts/{id}/complete-work` | Contractor (of the contract) | 2.14 CompleteWork; starts the P16 timer |
| POST | `/api/job-contracts/{id}/approve-work` | Customer (of the contract) | 2.15 ApproveWork; release, payout and task Completed follow |
| POST | `/api/job-contracts/{id}/request-revision` | Customer (of the contract) | 2.17 RequestRevision; 409 `JobContract.RevisionLimitReached` after `MaxRevisions` |
| POST | `/api/job-contracts/{id}/review-contractor` | Customer (of the contract) | 2.26 ReviewContractor; body `rating` (1–5), `comment` |
| POST | `/api/job-contracts/{id}/review-customer` | Contractor (of the contract) | 2.27 ReviewCustomer; same body |
| GET | `/api/job-contracts/mine` | any logged-in user | read: my contracts, as customer or contractor |
| POST | `/api/job-contracts/{id}/cancel` | Customer (of the contract) | 2.4 CancelTask; only Funded (D-113); 409 `JobContract.WorkAlreadyStarted` / `CannotCancel` |
| POST | `/api/job-contracts/{id}/withdraw` | Contractor (of the contract) | 2.5 WithdrawFromTask; only Funded (D-113) |
| POST | `/api/tasks/{id}/repost` | Customer (owner) | 2.12 RepostTask: Closed → Draft (D-116) |
| GET | `/api/wallet/me` | Customer | read model "Discount credit balance" (D-115) |
| POST | `/api/job-contracts/{id}/reject-work` | Customer (of the contract) | 2.18 RejectWork; only WorkCompleted; dispute window `Marketplace:DisputeWindowAfterRejection` (D-119) |
| POST | `/api/job-contracts/{id}/dispute` | customer or contractor of the contract | 2.19 RaiseDispute; body `text`, `evidenceUrls`; one per contract (D-121) |
| GET | `/api/disputes/{id}` | customer or contractor of the contract | the dispute, its evidence and outcome |
| POST | `/api/disputes/{id}/evidence` | customer or contractor of the contract | AddDisputeEvidence while open (D-121) |
| GET | `/api/admin/disputes?status=&page=&pageSize=` | Admin | read model "Open disputes with evidence and chat" (`status` Open by default, or All) |
| GET | `/api/admin/disputes/{id}` · `/api/admin/disputes/{id}/chat` | Admin | one dispute; the parties' chat |
| POST | `/api/admin/disputes/{id}/resolve` | Admin | 2.22 ResolveDispute; body `outcome`, `contractorPercent`, `note` (D-122) |
| POST | `/api/admin/job-contracts/{id}/cancel` | Admin | cancel a contract of a suspended contractor, full refund (D-125) |
| POST | `/api/admin/contractor-profiles/{id}/lift-suspension` | Admin | lift a suspension (D-125) |

Development only: `/swagger`, `/openapi/v1.json`, `/hangfire`.

## Run with Docker

```bash
cp .env.example .env        # replace every placeholder value
docker compose up --build   # API + SQL Server; migrations and Admin seed on startup
```

Swagger UI: `http://localhost:8080/swagger`. Emails: `docker compose exec api ls App_Data/mail`. SQL Server from the host:
`127.0.0.1,14333` (user `sa`). `docker compose down -v` removes containers and data. The Hangfire dashboard is not reachable
through Docker (local requests only, D-129).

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
- Payments use `FakePaymentGateway`; no real money moves. Any non-empty `paymentMethodToken` works. To simulate problems,
  set `Payments:Fake:AuthorizeOutcome` or `Payments:Fake:CaptureOutcome` to `Succeed`, `Decline`, `Unavailable` or
  `SucceedButResponseLost` or `SucceedButNeverAnswer` in `appsettings.Development.json` (no restart needed);
  `Payments:Fake:RefundOutcome` likewise, and `Payments:Fake:StatusLookupDown` = true makes every status lookup answer
  Unknown. Void always succeeds. The API refuses to
  start in Production with the fake unless `Payments:Fake:AllowInProduction` is true (D-082).
- After authorizing, the capture runs through the outbox (up to about 10 seconds), then the contract becomes `Funded`;
  read `GET /api/job-contracts/{id}`.
- Work: the contractor calls `start-work`, then `complete-work`; the customer calls `approve-work` (or `request-revision`, at most
  `Marketplace:MaxRevisions` = 3 times). Without an answer the work is approved after `Marketplace:AutoApproveAfter` (48 h).
  Release and payout then run through the outbox; the contractor sees fee and net in `payout` on the contract. To simulate a
  payout problem set `Payments:Fake:PayoutOutcome` (`Succeed`, `Decline`, `Unavailable`, `SucceedButResponseLost`,
  `SucceedButNeverAnswer`). Payout retries use `Marketplace:PaymentRetryDelay` and `Marketplace:PayoutMaxRetries` (3).
- Cancellation after funding (4b): the customer calls `cancel`, the contractor `withdraw`, both only before `start-work`. The
  refund (minus the late fee) and the payout of the fee run through the outbox. If the contractor has not pressed `start-work`
  by `ScheduledDate + Marketplace:NoShowGracePeriod` (2 h), the contract is a no-show: full refund, a discount credit of
  `Marketplace:NoShowDiscountCreditAmount` (`GET /api/wallet/me`), task Closed; the customer can `repost` it as a draft.
- Reject and dispute (4c): the customer calls `reject-work`; either side calls `dispute` before
  `Marketplace:DisputeWindowAfterRejection` (48 h) ends, or the customer is refunded in full. An Admin reads
  `/api/admin/disputes` and resolves with `ForContractor`, `ForCustomer` or `WithSplit` + `contractorPercent`. Penalties follow
  `Marketplace:PenaltyLadder`; fines (`Marketplace:ContractorFineAmount`) are taken from the next payouts; a suspension keeps
  jobs within `Marketplace:SuspensionKeepWindow` (24 h) and an Admin lifts it with `lift-suspension`.
- Payment settings not in spec §10: `Marketplace:PaymentRetryDelay` (1 minute), `Marketplace:PaymentMaxRetries` (30),
  `Marketplace:PaymentConfirmationCutoff` (6 hours), `Marketplace:PaymentConfirmationMaxDuration` (3 days),
  `Payments:Confirmation:Cron` (`0 * * * *`, UTC), `Payments:Reconciliation:Cron` (`0 3 * * *`, UTC) and
  `Payments:Reconciliation:GracePeriod` (1 hour). Admin alerts go to every Admin account's email (`App_Data/mail` locally).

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

1. Owner review and merge of the `cv-ready` PR. PR #18 is merged; `phase-4a`, `phase-4b`, `phase-4c` and `phase-4-main` are
   deleted locally and on `origin`.
2. Before making the repository public: re-run gitleaks on the history (D-132), then turn on branch protection for `main`, which a
   public repo gets on the Free plan (see open items). The CI badge in the README shows only once the repo is public.
3. Phase 5 when the owner starts it (see "Planned (Phase 5)").

## Planned (Phase 5)

Owner request, 2026-11-29. Not built; to be planned in a review document like Phase 4.

- **Check-in code:** at the job the customer is shown a check-in code (QR code and 6 digits) for the contract.
- **StartWork requires it:** the contractor enters or scans the customer's code; StartWork is refused without the right code.
- **"Customer not present" report with GPS:** the contractor can report that the customer is not there, with his GPS position,
  so a contractor who came but could not start is not marked no-show.
- Also still planned: real payment gateway with webhooks, frontend, SignalR chat (spec §13 Phase 5).

## Open items

- **Branch protection on `main` skipped**: the repo is private on the GitHub Free plan, where branch protection
  and rulesets are not available. Needs GitHub Pro or a public repo. Steps are in the CI hand-over
  (require `Build and test` + `Secret scan (gitleaks)`, require PRs, block force pushes).
- Swagger UI is not covered by automated tests (only mapped in Development); checked manually.
- Docker: `docker-compose.yml` is not run in CI; it was checked once by hand (D-129). The Hangfire dashboard is not reachable
  through Docker.
- The XML comments on `EscrowPaymentStatus.VoidFailed` / `RefundFailed` still say "Terminal", although an Admin can move them on
  since D-112 (D-131). Comment-only fix, left for a code PR.
- Test projects are on xunit v2 with `xunit.runner.visualstudio` 4.x (which targets xunit v3). Works today
  (all tests discovered); consider migrating to xunit v3.
- Outbox messages that exhaust `Outbox:MaxAttempts` are only logged; no Admin view yet.
- Phase 4b: the discount credit is issued and shown but cannot be spent on a payment yet (owner choice, D-115).
- Phase 4b: contracts funded before migration `Phase4bCancellationNoShow` have no `NoShowAtUtc` and no P12 timer; recreate the
  local database (like D-076).
- Phase 4b: P12 timers and StartWork reminders are not cancelled after StartWork or a cancellation; they do nothing when they
  fire (like P4, P6, P16).
- Phase 4a: escrow payments and payouts with `NeedsAdmin` are now settled through the Admin payment tools (D-109 … D-112);
  the Admin still talks to the provider outside the app. There is no Admin screen for the audit log beyond the details endpoints.
- Phase 3b: AutoApproveWork timers are not cancelled after approval or a revision; they do nothing when they fire (D-096),
  like P4/P6.
- Phase 3b: the customer's rating (reviews written by contractors) has no read model yet (D-103).
- **Phase 5 (real gateway):** besides asking `GetOperationStatusAsync` every hour, handle the provider's webhooks to learn
  payment results (authorization, capture, void, refund) as soon as they are known (D-086, D-092, D-094).
- Phase 3a: contracts hired before migration `Phase3aPayments` have no P10 timer (D-076); recreate the local database.
- Phase 4c: a suspended contractor keeps `account_valid = true` (D-125, ⚠ spec §2 and §9); only unconfirmed accounts are invalid.
- Phase 4c: P17 and P22 rejection timers are not cancelled after a dispute; they do nothing when they fire.
- Phase 4c: dispute evidence is text and links only (owner rule 4); no uploads.
- Phase 2: verification documents are URLs only; no upload/storage (like task photos).
- Phase 2: P4/P6 timers are not cancelled when the state moves on (they no-op when they fire); Hangfire keeps one
  scheduled job per offer / bidding round.
- Phase 2: emails are plain notices without links (frontend URLs come with the frontend).
- Local `dotnet-ef` tool is 10.0.12, runtime packages are 10.0.15 (harmless warning): `dotnet tool update -g dotnet-ef`.
