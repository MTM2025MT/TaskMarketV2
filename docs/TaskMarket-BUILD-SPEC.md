# TaskMarket - Build Specification

This file is the single source of truth for building the new TaskMarket backend.
It was produced from an Event Storming session (Miro board "Event Storming: Marketplace Flow v2")
and the decisions taken after it. Read the whole file before writing any code.
 
---

## 0. How to work (read first)

1. Build in the phases of section 13, in order. Do not start a phase before the previous one builds and its tests pass.
2. Inside each phase: Domain + unit tests first, then Application, then Infrastructure, then API.
3. At the end of each phase, stop and give a short report: what was built, what tests exist, any assumption you made. Wait for approval before the next phase.
4. Every row of the event tables (section 7) must become at least one domain unit test in the form:
   given state -> when command -> then event (or error).
5. Never invent business rules. If something is not in this file, use the assumption in section 15, or ask.
6. Names in this file are final. Use them exactly (commands, events, aggregates, policies).
7. Never put secrets in appsettings.json. Use `dotnet user-secrets` locally and environment variables in deployment.

---

## 1. Product in one paragraph

A marketplace where a **Customer** posts a home-service task and hires a **Contractor**, either by sending a
**direct offer** to one contractor or by publishing the task for **public bidding**. Both sides can negotiate.
After hiring, the customer pays into **escrow**. The contractor does the work; the customer approves, asks for a
revision, or rejects. Disputes are resolved by an **Admin**. When the work is approved, escrow is released,
the platform fee is deducted and the contractor is paid out. Both sides can then review each other.

Actors: `Customer`, `Contractor`, `Admin`, `Guest` (not registered yet), `System` (policies and timers).
Use the word **Customer** everywhere. Never `Homeowner`, `Client` or `User` for the customer role.

---

## 2. The old repository

Old repo: https://github.com/MTM2025MT/TaskMarket

It is a single .NET 8 project (Controllers, Handlers, Repositories, anemic Models). **Do not modify it and do not
copy its domain models.** Use it only as a reference for the technical plumbing below.

### Reuse (as ideas / setup, rewritten cleanly)

| What | Where in old repo | Notes |
| --- | --- | --- |
| ASP.NET Core Identity with `int` keys | `Program.cs`, `Models/User.cs` | Identity handles password and login only. Domain state lives in `UserAccount`. |
| JWT access token (15 min) + refresh token in HttpOnly cookie | `Helpers/GenerateToken.cs` | Keep the design. Read Issuer/Audience from configuration in both generation and validation (old code hard-codes them in `Program.cs`). |
| `account_valid` claim checked in `OnTokenValidated` | `Program.cs` | Keep. A suspended contractor or inactive account must get `account_valid = false`. |
| Verification email | `Helpers/VerificationOfEmail.cs` | Old code has a bug: validation reads `Jwt:Key`, which does not exist, so verify-email crashes. Use Identity's built-in email confirmation token instead of a custom JWT. Send mail with MailKit, not `SmtpClient`. |
| `ErrorOr` for results | all handlers | Use ErrorOr everywhere instead of a custom Result type. |
| CORS for React on `http://localhost:5173` | `Program.cs` | Keep. |
| `decimal(18,2)` for money, `DeleteBehavior.Restrict` | `ApplicationDbContext.cs` | Apply in the new EF configurations. |
| Service categories and contractor skills | `Models/ServiceCategory.cs`, `Models/ContractorSkill.cs` | Not on the board, but matching needs them. Model as part of `Task` and `ContractorProfile`. |
| Task photos | `Models/TaskMedia.cs` | Part of `Task`. |
| Bogus seeding | `Models/DatabaseSeeder.cs` | Rewrite for the new model. |

### Do not reuse

- `HiringRequest`, `JobOffer`, `OfferApplication`, `Payment` models (replaced by the aggregates below).
- `Contractor` inheriting from `User`. In the new model a contractor is a `ContractorProfile` attached to a `UserAccount`.
- One repository per table. New code has one repository per aggregate root only.
- Returning EF entities from controllers with `ReferenceHandler.IgnoreCycles`. New API returns DTOs only.
- Old migrations, `WeatherForecast`, and anything with secrets in `appsettings.json`.

---

## 3. Tech stack

| Concern | Choice |
| --- | --- |
| Runtime | .NET 10 (LTS). .NET 8 support ended on 10 Nov 2026. |
| Database | SQL Server + EF Core 10 |
| Auth | ASP.NET Core Identity + JWT bearer + refresh token cookie |
| Results / errors | ErrorOr, mapped to ProblemDetails in the API |
| Commands, queries, policies | MediatR (check its current license terms) or a free mediator such as `Mediator` (source generated). Same pattern either way. |
| Validation | FluentValidation, run in a pipeline behavior |
| Background jobs, timers, outbox processing | Hangfire with SQL Server storage |
| Payments | `IPaymentGateway` interface + `FakePaymentGateway` (configurable success/failure). Real gateway is out of scope for now. |
| Email | MailKit behind `IEmailSender` |
| Tests | xUnit (+ FluentAssertions or Shouldly) |

---

## 4. Solution structure

One solution, four source projects, one test project. Modules are **folders**, not separate projects.
One database, one `DbContext`.

```text
TaskMarket.sln
  src/
    TaskMarket.Domain/
      Common/          AggregateRoot, Entity, IDomainEvent, DomainErrors
      Identity/        UserAccount, ContractorProfile
      Marketplace/     Task, DirectOffer, Bid
      Communication/   ChatChannel
      Execution/       JobContract, DisputeTicket, Review
      Finance/         EscrowPayment, CustomerWallet, Payout
    TaskMarket.Application/
      Common/          behaviors (validation, logging), interfaces (IPaymentGateway, IEmailSender, IClock, IJobScheduler)
      <Module>/Commands, <Module>/Queries, <Module>/Policies
    TaskMarket.Infrastructure/
      Persistence/     AppDbContext, EF configurations, repositories, Outbox
      Identity/        Identity setup, JWT, refresh tokens
      Payments/        FakePaymentGateway
      Email/           MailKit sender
      Jobs/            Hangfire setup, outbox processor, scheduled policy jobs
    TaskMarket.Api/
      Controllers (or minimal API endpoints), ProblemDetails mapping, auth policies
  tests/
    TaskMarket.Domain.Tests/
```

Rule: a module never changes another module's aggregate directly. Cross-module effects happen only through
domain events and policies.

Note: `Task` clashes with `System.Threading.Tasks.Task`. Name the class `TaskItem` in code
(keep the term "Task" in docs and API routes), or use a namespace alias consistently.

---

## 5. Core building blocks

- `AggregateRoot` collects domain events (`AddDomainEvent`, `DomainEvents`, `ClearDomainEvents`).
- Every state change is a method on the aggregate that checks its rules (section 9), changes state, and raises
  exactly the event(s) named in section 7. Setters are private.
- Command handlers: load aggregate -> call method -> save. They return `ErrorOr<T>`.
- **Policies**: one class per policy (section 8). A policy handles a domain event and sends exactly the System
  command named in the table. A policy never changes state itself.
- **Outbox**: when `SaveChanges` runs, domain events are serialized into an `OutboxMessages` table in the same
  transaction. A Hangfire recurring job dispatches them to their policy handlers, marks them processed, and retries
  failures. Handlers must be idempotent (safe to run twice).
- **Time-based policies**: the policy schedules a Hangfire job for the deadline. When the job fires it sends the
  System command. The command re-checks the aggregate state and does nothing if the state has moved on.
- **Payment calls**: every call to `IPaymentGateway` passes an idempotency key = `{EscrowPaymentId}:{operation}`.
- `IClock` abstraction for time so rules can be tested.
- Ids: `Guid` for aggregates. Identity user id stays `int`; `UserAccount` stores it.

---

## 6. Aggregates

| Aggregate | Module | Responsible for |
| --- | --- | --- |
| UserAccount | Identity | Registration, verification token, confirmation |
| ContractorProfile | Identity | Profile, skills/categories, city, identity verification, activation, penalty count, suspension |
| Task (TaskItem) | Marketplace | Draft, publish, matching, bidding window, close, repost, return to draft, photos |
| DirectOffer | Marketplace | Direct offer to one contractor and its negotiation |
| Bid | Marketplace | A contractor's bid on a published task and its negotiation |
| ChatChannel | Communication | Chat between customer and contractor, messages, read state |
| JobContract | Execution | Contract after hire: price, scheduled date, cancel, no-show, start, complete, approve, revision, reject, disputed flag |
| DisputeTicket | Execution | Dispute and its resolution |
| Review | Execution | Reviews by both sides |
| EscrowPayment | Finance | Authorize, capture, freeze, refund (full / minus fee), release, split |
| CustomerWallet | Finance | Discount credit balance |
| Payout | Finance | Platform fee deduction, contractor payout, retries |

---

## 7. Event model

Columns: Actor, Command, Aggregate, Event(s), Policies triggered by the event (codes from section 8).
When a command has several events, they are alternative outcomes unless stated otherwise.

### Phase 0 - Identity & Access

| # | Actor | Command | Aggregate | Event(s) | Triggers |
| --- | --- | --- | --- | --- | --- |
| 0.1 | Guest | RegisterAccount | UserAccount | AccountRegistered | P1 |
| 0.2 | System | SendVerificationToken | UserAccount | VerificationTokenSent | - |
| 0.3 | Guest | ConfirmUserAccount | UserAccount | UserConfirmed / VerificationTokenExpired | - |
| 0.4 | Guest | ResendVerificationToken | UserAccount | VerificationTokenSent | - |
| 0.5 | Contractor | SubmitContractorProfile | ContractorProfile | ProfileSubmitted | - |
| 0.6 | Admin | VerifyContractorIdentity | ContractorProfile | ContractorIdentityVerified | P2 |
| 0.7 | Admin | RejectContractorIdentity | ContractorProfile | ContractorIdentityRejected (contractor may resubmit) | - |
| 0.8 | System | ActivateContractor | ContractorProfile | ContractorActivated | - |

### Phase 1 - Discovery & Matching

Every direct offer and bid carries a **price** and a **proposed scheduled date**.

Start

| # | Actor | Command | Aggregate | Event(s) | Triggers |
| --- | --- | --- | --- | --- | --- |
| 1.1 | Customer | CreateTaskDraft | Task | TaskDraftCreated | - |

Branch A - Direct offer

| # | Actor | Command | Aggregate | Event(s) | Triggers |
| --- | --- | --- | --- | --- | --- |
| 1.2 | Customer | SendDirectOffer | DirectOffer | DirectOfferSent | P3, P4 |
| 1.3 | Contractor | AcceptDirectOffer | DirectOffer | DirectOfferAccepted | P7 |
| 1.4 | Contractor | DeclineDirectOffer | DirectOffer | DirectOfferDeclined | P9 |
| 1.5 | System | ExpireDirectOffer | DirectOffer | DirectOfferExpired | P9 |
| 1.6 | Customer or Contractor | SubmitCounterOffer | DirectOffer | CounterOfferSubmitted | - |
| 1.7 | Customer or Contractor (the side that did not send the last offer) | AcceptCounterOffer | DirectOffer | CounterOfferAccepted | P7 |
| 1.8 | Customer or Contractor (the side that did not send the last offer) | RejectCounterOffer | DirectOffer | CounterOfferRejected | - |
| 1.9 | Customer or Contractor | EndDirectOfferNegotiation | DirectOffer | DirectOfferNegotiationEnded | P9 |

Branch B - Public bidding

| # | Actor | Command | Aggregate | Event(s) | Triggers |
| --- | --- | --- | --- | --- | --- |
| 1.10 | Customer | PublishTask | Task | TaskPublished | P5, P6 |
| 1.11 | System | MatchContractors | Task | TaskMatchedWithContractors (notify matched contractors) | - |
| 1.12 | Contractor | SubmitBid | Bid | BidSubmitted | P3 |
| 1.13 | Contractor | WithdrawBid | Bid | BidWithdrawn | - |
| 1.14 | Customer or Contractor | SubmitCounterBid | Bid | CounterBidSubmitted | - |
| 1.15 | Customer or Contractor (the side that did not send the last offer) | AcceptCounterBid | Bid | CounterBidAccepted | P7, P8 |
| 1.16 | Customer or Contractor (the side that did not send the last offer) | RejectCounterBid | Bid | CounterBidRejected | - |
| 1.17 | Customer or Contractor | EndBidNegotiation | Bid | BidNegotiationEnded (this bid only, not the task) | - |
| 1.18 | Customer | AcceptBid | Bid | BidAccepted | P7, P8 |
| 1.19 | System | RejectOtherBids | Bid | BidRejected (for each other bid) | - |
| 1.20 | System | CloseBidding | Task | BiddingClosed | P9 (only if nobody was hired) |

Hire and return

| # | Actor | Command | Aggregate | Event(s) | Triggers |
| --- | --- | --- | --- | --- | --- |
| 1.21 | System | HireContractor | JobContract (created) + Task marked Assigned | ContractorHired (price, scheduled date, customer, contractor, task) | P10; customer is asked to pay (2.1) |
| 1.22 | System | ReturnTaskToDraft | Task | TaskReturnedToDraft | - |

Chat (supporting)

| # | Actor | Command | Aggregate | Event(s) | Triggers |
| --- | --- | --- | --- | --- | --- |
| 1.23 | System | OpenChatChannel | ChatChannel | ChatChannelCreated (one channel per customer-contractor-task; reuse if it exists) | - |
| 1.24 | Customer or Contractor | SendMessage | ChatChannel | MessageSent | - |
| 1.25 | Customer or Contractor | MarkMessageAsRead | ChatChannel | MessageRead | - |

### Phase 2 - Contract, Escrow & Execution

Payment and escrow

| # | Actor | Command | Aggregate | Event(s) | Triggers |
| --- | --- | --- | --- | --- | --- |
| 2.1 | Customer | AuthorizePaymentMethod (calls gateway) | EscrowPayment | PaymentMethodAuthorized / PaymentAuthorizationFailed (customer can retry within the payment window) | P11 |
| 2.2 | System | CaptureEscrowFunds (calls gateway) | EscrowPayment | EscrowFunded / EscrowFundingFailed (retry within the payment window) | P12 |
| 2.3 | System | CancelHire | JobContract | HireCancelled | P9 |

Cancellation and no-show

| # | Actor | Command | Aggregate | Event(s) | Triggers |
| --- | --- | --- | --- | --- | --- |
| 2.4 | Customer | CancelTask | JobContract | TaskCancelledByCustomer | P13 |
| 2.5 | Contractor | WithdrawFromTask | JobContract | TaskCancelledByContractor | P14, P22 |
| 2.6 | System | MarkContractorNoShow | JobContract | ContractorNoShow | P14, P15, P22 |
| 2.7 | System | RefundEscrowMinusCancellationFee (calls gateway) | EscrowPayment | CancellationFeeCharged + EscrowPartiallyRefunded (both) | - |
| 2.8 | System | RefundEscrowInFull (calls gateway) | EscrowPayment | EscrowRefunded | - |
| 2.9 | System | PenalizeContractor | ContractorProfile | ContractorWarned (1st) / ContractorFined (2nd-5th) / ContractorSuspended (6th) | - |
| 2.10 | System | IssueDiscountCredit | CustomerWallet | DiscountCreditIssued | - |
| 2.11 | System | CloseTask | Task | TaskClosed | - |
| 2.12 | Customer | RepostTask (optional) | Task | TaskPublished (back to bidding, triggers P5, P6) | P5, P6 |

Work execution

| # | Actor | Command | Aggregate | Event(s) | Triggers |
| --- | --- | --- | --- | --- | --- |
| 2.13 | Contractor | StartWork | JobContract | WorkStarted | - |
| 2.14 | Contractor | CompleteWork | JobContract | WorkCompleted | P16 |

Approval, revision, rejection

| # | Actor | Command | Aggregate | Event(s) | Triggers |
| --- | --- | --- | --- | --- | --- |
| 2.15 | Customer | ApproveWork | JobContract | WorkApproved | P19 |
| 2.16 | System | AutoApproveWork | JobContract | WorkAutoApproved | P19 |
| 2.17 | Customer | RequestRevision | JobContract | RevisionRequested (state returns to WorkStarted; contractor sends CompleteWork again) | - |
| 2.18 | Customer | RejectWork | JobContract | WorkRejected | P17 |

Dispute

| # | Actor | Command | Aggregate | Event(s) | Triggers |
| --- | --- | --- | --- | --- | --- |
| 2.19 | Customer or Contractor | RaiseDispute | DisputeTicket | DisputeRaised | P18 |
| 2.20 | System | FreezeEscrow | EscrowPayment | EscrowFrozen | - |
| 2.21 | System | MarkContractDisputed | JobContract | ContractMarkedDisputed (stops auto-approve and auto-refund) | - |
| 2.22 | Admin | ResolveDispute | DisputeTicket | DisputeResolvedForContractor / DisputeResolvedForCustomer / DisputeResolvedWithSplit (carries contractor %) | P19 / P14 / P21 |
| 2.23 | System | SplitEscrowFunds (calls gateway for the customer share) | EscrowPayment | EscrowSplit | P20 |

Release and payout

| # | Actor | Command | Aggregate | Event(s) | Triggers |
| --- | --- | --- | --- | --- | --- |
| 2.24 | System | ReleaseEscrowFunds | EscrowPayment | EscrowReleased | P20 |
| 2.25 | System | PayoutContractor (calls gateway) | Payout | PlatformFeeDeducted + ContractorPaidOut / ContractorPayoutFailed | P20 on failure |

Reviews (optional, only after EscrowReleased)

| # | Actor | Command | Aggregate | Event(s) | Triggers |
| --- | --- | --- | --- | --- | --- |
| 2.26 | Customer | ReviewContractor | Review | ContractorReviewed | - |
| 2.27 | Contractor | ReviewCustomer | Review | CustomerReviewed | - |

---

## 8. Policies

Each policy is one class, named `<Name>Policy`. "Timer" means it schedules a Hangfire job.

| Code | Rule | Listens to | Sends |
| --- | --- | --- | --- |
| P1 | When an account is registered, send the verification token | AccountRegistered | SendVerificationToken |
| P2 | When contractor identity is verified, make the contractor available for matching | ContractorIdentityVerified | ActivateContractor |
| P3 | When a direct offer is sent or a bid is submitted, open a chat between the two parties | DirectOfferSent, BidSubmitted | OpenChatChannel |
| P4 | Timer: if a direct offer gets no response within `OfferResponseTimeout`, expire it | DirectOfferSent | ExpireDirectOffer |
| P5 | When a task is published, match it with available contractors and notify them | TaskPublished | MatchContractors |
| P6 | Timer: when the bidding window ends, close bidding | TaskPublished | CloseBidding |
| P7 | When both sides agree, hire the contractor and create the contract | DirectOfferAccepted, CounterOfferAccepted, BidAccepted, CounterBidAccepted | HireContractor |
| P8 | When a bid is accepted, reject the other bids and close bidding | BidAccepted, CounterBidAccepted | RejectOtherBids, CloseBidding |
| P9 | When a task is left without a contractor, return it to draft | DirectOfferDeclined, DirectOfferExpired, DirectOfferNegotiationEnded, BiddingClosed (no hire), HireCancelled | ReturnTaskToDraft |
| P10 | Timer: if escrow is not funded within `PaymentWindow` after hiring, cancel the hire | ContractorHired | CancelHire |
| P11 | When the payment method is authorized, capture the funds into escrow | PaymentMethodAuthorized | CaptureEscrowFunds |
| P12 | Timer: if work has not started `NoShowGracePeriod` after the scheduled time, mark a no-show | EscrowFunded | MarkContractorNoShow |
| P13 | When the customer cancels, charge the cancellation fee and refund the rest | TaskCancelledByCustomer | RefundEscrowMinusCancellationFee |
| P14 | When the contractor is at fault, refund the customer in full and penalize the contractor | TaskCancelledByContractor, ContractorNoShow, DisputeResolvedForCustomer | RefundEscrowInFull, PenalizeContractor |
| P15 | When the contractor does not show up, give the customer a discount credit | ContractorNoShow | IssueDiscountCredit |
| P16 | Timer: if the customer does not respond within `AutoApproveAfter` of completion, approve automatically | WorkCompleted | AutoApproveWork |
| P17 | Timer: if work is rejected and the contractor raises no dispute within `DisputeWindowAfterRejection`, refund the customer in full (no penalty) | WorkRejected | RefundEscrowInFull |
| P18 | When a dispute is raised, freeze escrow and mark the contract disputed | DisputeRaised | FreezeEscrow, MarkContractDisputed |
| P19 | When work is approved, auto-approved, or the dispute is resolved for the contractor, release escrow | WorkApproved, WorkAutoApproved, DisputeResolvedForContractor | ReleaseEscrowFunds |
| P20 | When escrow is released or split, deduct the platform fee and pay the contractor; on failure retry up to `PayoutMaxRetries`, then flag for Admin | EscrowReleased, EscrowSplit, ContractorPayoutFailed | PayoutContractor |
| P21 | When a dispute is resolved with a split, refund the customer share and release the contractor share | DisputeResolvedWithSplit | SplitEscrowFunds |
| P22 | When the contractor cancels or does not show up, close the task (the customer may repost it) | TaskCancelledByContractor, ContractorNoShow | CloseTask |

---

## 9. Business rules (aggregate invariants)

```text
UserAccount
- ConfirmUserAccount only if not confirmed and the token is not expired; otherwise raise VerificationTokenExpired.
- ResendVerificationToken only for unconfirmed accounts.

ContractorProfile
- ActivateContractor only after ContractorIdentityVerified.
- Only active, non-suspended contractors can be matched, receive direct offers, or bid.
- PenalizeContractor increments PenaltyCount (never reset):
  1 -> ContractorWarned (bad rating), 2..5 -> ContractorFined (amount from config), 6 -> ContractorSuspended
  (removed from matching and account_valid = false).

Task
- PublishTask and SendDirectOffer only from Draft, with category, city and a future ScheduledDate.
- Accepting an offer or bid is refused if a contractor is already hired.
- ReturnTaskToDraft only when no active JobContract exists.
- CloseTask after contractor cancel or no-show. RepostTask moves a Closed task back to Published.

DirectOffer / Bid
- Price must be > 0. Proposed date must be in the future.
- The side that sent the last offer may send another one only if it improves the price for the other side:
  contractor must lower it, customer must raise it. Alternating sides may send any positive price.
- Only the side that did NOT send the last offer can accept or reject it.
- No action is allowed in a terminal state: Accepted, Declined, Expired, NegotiationEnded, Rejected, Withdrawn.
- When one bid is accepted, every other bid on the task is rejected and bidding closes.

JobContract
- StartWork only when escrow is funded and work has not started.
- MarkContractorNoShow only when funded, not started, and now >= ScheduledDate + NoShowGracePeriod.
- CancelTask / WithdrawFromTask only before WorkCompleted.
- RequestRevision only in WorkCompleted and RevisionCount < MaxRevisions (3); state returns to WorkStarted.
  After the limit the customer can only approve, reject or raise a dispute.
- RejectWork only in WorkCompleted.
- AutoApproveWork only if still WorkCompleted and not disputed.

DisputeTicket
- RaiseDispute only when the contract is WorkCompleted or WorkRejected.
- Only one open dispute per contract.
- ResolveDispute is Admin only: ForContractor | ForCustomer | WithSplit(contractorPercent 1..99).

Review
- Allowed only after EscrowReleased. One review per side per contract. Rating 1..5.

EscrowPayment
- CaptureEscrowFunds only after PaymentMethodAuthorized.
- While Frozen, release and refund are refused unless the command comes from a dispute resolution.
- Released, Refunded, PartiallyRefunded and Split are terminal: any further money operation is refused.
- Customer cancellation fee = 0 if cancelled CancellationFreeBefore (24h) or more before ScheduledDate,
  otherwise CancellationFeePercent of the amount.

Payout
- Net amount = released amount (or contractor share of a split) - PlatformFeePercent.
- Retry a failed payout at most PayoutMaxRetries (3) times, then mark NeedsAdmin.

CustomerWallet
- Balance never goes below 0. Discount credit can be applied to the next payment.
```

---

## 10. Configuration (defaults, all in appsettings under `Marketplace`)

| Key | Default |
| --- | --- |
| OfferResponseTimeout | 24h |
| BiddingWindow | 3 days |
| PaymentWindow | 24h |
| NoShowGracePeriod | 2h |
| AutoApproveAfter | 48h |
| DisputeWindowAfterRejection | 48h |
| MaxRevisions | 3 |
| CancellationFreeBefore | 24h |
| CancellationFeePercent | 10 |
| PlatformFeePercent | 10 |
| ContractorFineAmount | 50 |
| NoShowDiscountCreditAmount | 50 |
| PayoutMaxRetries | 3 |
| Penalty ladder | 1 = warning, 2..5 = fine, 6 = suspension |

The percentages and amounts are placeholders and will be changed later. Never hard-code them.

---

## 11. Read models (queries)

| Query | Used by | Used before |
| --- | --- | --- |
| Available contractors by category and city (+ rating) | System, Customer | MatchContractors, SendDirectOffer |
| Contractor public profile with rating and past jobs | Customer | SendDirectOffer, AcceptBid |
| Open tasks for bidding (by category and city) | Contractor | SubmitBid |
| Offers and bids on my task | Customer | AcceptBid, SubmitCounterBid |
| My offers / my bids | Contractor | Accept / counter |
| Contract status, scheduled date, escrow state | Customer, Contractor | CancelTask, StartWork, ApproveWork |
| Open disputes with evidence and chat | Admin | ResolveDispute |
| Profiles awaiting verification | Admin | VerifyContractorIdentity |
| Payouts needing Admin | Admin | manual follow-up |
| Discount credit balance | Customer | AuthorizePaymentMethod |
| Chat messages | Customer, Contractor | SendMessage |

---

## 12. External systems

| System | Used by |
| --- | --- |
| Payment gateway (`IPaymentGateway`, fake for now) | AuthorizePaymentMethod, CaptureEscrowFunds, RefundEscrowInFull, RefundEscrowMinusCancellationFee, SplitEscrowFunds, PayoutContractor |
| Email / notifications (`IEmailSender`, `INotificationService`) | SendVerificationToken, MatchContractors, and notifications on offers, hire, payment, completion, dispute |
| Identity verification | Manual by Admin for now (no external provider) |

---

## 13. Build phases

### Phase 1 - Skeleton and identity (board phase 0)
- Solution and projects from section 4 on .NET 10.
- Building blocks from section 5: AggregateRoot, domain events, DbContext, Outbox, Hangfire, validation behavior, ProblemDetails mapping.
- Identity + JWT + refresh token (section 2), email confirmation fixed.
- Rows 0.1 to 0.8 and policies P1, P2.
- Done when: a user can register, confirm, log in and refresh; a contractor can submit a profile, be verified by Admin and become available; all row tests pass.

### Phase 2 - Tasks, offers, bidding, hire (board phase 1)
- Rows 1.1 to 1.25 and policies P3 to P9.
- Categories, city, photos on Task; skills and city on ContractorProfile.
- Chat as plain REST first (SignalR later, optional).
- Done when: both branches reach ContractorHired, timers expire offers and close bidding, and an unhired task returns to draft.

### Phase 3 - Happy path of payment and work
- Rows 2.1 to 2.3, 2.13 to 2.17, 2.24 to 2.27 and policies P10, P11, P16, P19, P20.
- Done when: a task goes from draft to review with no manual database edits, using the fake gateway.

### Phase 4 - Cancellation, penalties, rejection, dispute
- Rows 2.4 to 2.12, 2.18 to 2.23 and policies P12 to P15, P17, P18, P21, P22.
- Admin endpoints for disputes and payouts needing attention.
- Done when: every arrow on the board has a passing test.

### Phase 5 - Later (not now)
- Real payment gateway, frontend, SignalR chat.

---

## 14. API conventions

- Routes are resource based, for example `POST /api/tasks/{id}/publish`, `POST /api/offers/{id}/accept`.
- Commands from users only. System commands are never exposed as endpoints.
- Authorization by role: Customer, Contractor, Admin. Ownership is checked in the handler (a customer can only act on their own task, etc.).
- `ErrorOr` errors map to ProblemDetails: Validation -> 400, NotFound -> 404, Conflict (invalid state) -> 409, Forbidden -> 403.
- Return DTOs only. Use pagination on list queries.
- Swagger/OpenAPI enabled in Development.

---

## 15. Assumptions (use these unless told otherwise)

- One account can be both Customer and Contractor (contractor = extra profile).
- Matching = same category + same city, active and not suspended contractors.
- Currency: one currency for the whole platform, stored as decimal(18,2).
- The customer pays the agreed contract price; the platform fee is taken from the contractor's share.
- A contract is cancelled by the customer through CancelTask; there is no partial refund other than rule 2.7.
- Reviews are only allowed after a release, not after a refund.
- Chat channel is reused if one already exists for the same customer, contractor and task.

---

## 16. Testing

- Domain: one test class per aggregate; each row in section 7 and each rule in section 9 has at least one test.
- Policies: test that the right command is sent for the right event, and that running twice is harmless.
- Timer commands: test the "state moved on, do nothing" case.
- Integration: one end-to-end test per phase "Done when" sentence, using the fake gateway and a test database.
