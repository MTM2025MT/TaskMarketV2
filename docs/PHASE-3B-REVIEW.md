# Phase 3b – review before building

Scope: rows 2.13–2.17 and 2.24–2.27, policies P16, P19, P20 (spec §13, D-069).
Not in scope (Phase 4): cancel after funding, no-show, reject, dispute, penalties, Admin payment tools.

_Status: **approved by owner, 2026-11-27** (with the D-107 change). Not built yet: STEP 2 runs in a cloud session on
branch `phase-3b`. After the build this file is updated to match the code, with the test name next to each item in §3._

## 1. Endpoints

- POST /api/job-contracts/{id}/start-work – contractor of the contract – 2.13 StartWork: Funded → WorkStarted.
- POST /api/job-contracts/{id}/complete-work – contractor of the contract – 2.14 CompleteWork: WorkStarted → WorkCompleted; starts the auto-approve timer (P16).
- POST /api/job-contracts/{id}/approve-work – customer of the contract – 2.15 ApproveWork: WorkCompleted → WorkApproved; release and payout follow (P19, P20).
- POST /api/job-contracts/{id}/request-revision – customer of the contract – 2.17 RequestRevision: WorkCompleted → WorkStarted, at most MaxRevisions times.
- POST /api/job-contracts/{id}/review-contractor – customer of the contract – 2.26 ReviewContractor: body `rating` (1–5), optional `comment`.
- POST /api/job-contracts/{id}/review-customer – contractor of the contract – 2.27 ReviewCustomer: same body.
- GET /api/job-contracts/{id} and /mine – both parties – now also: work dates, revision count, reviews, escrow `Released`, payout (contractor only).
- GET /api/contractors and /api/contractors/{id} – Customer – now with rating, review count and past jobs (D-048).

System commands, never endpoints: AutoApproveWork (2.16), ReleaseEscrowFunds (2.24), PayoutContractor (2.25),
MarkTaskCompleted (D-107). GET /api/tasks/mine and /api/tasks/{id} show the new task status `Completed`.
Wrong person → 403, wrong state → 409, as before.

## 2. State flow

JobContract:

```mermaid
stateDiagram-v2
    direction LR
    [*] --> AwaitingPayment
    AwaitingPayment --> Funded: MarkContractFunded (3a)
    Funded --> WorkStarted: StartWork
    WorkStarted --> WorkCompleted: CompleteWork
    WorkCompleted --> WorkStarted: RequestRevision (count < MaxRevisions)
    WorkCompleted --> WorkApproved: ApproveWork / AutoApproveWork
    WorkApproved --> [*]
```

Task: Assigned → Completed when its contract is approved (D-107).

EscrowPayment and the new Payout:

```mermaid
stateDiagram-v2
    direction LR
    Funded --> Released: ReleaseEscrowFunds (P19)
    Released --> Paying: PayoutContractor (P20)
    Paying --> PaidOut: gateway OK
    Paying --> Paying: no answer – same key, retry
    Paying --> Declined: gateway says no
    Declined --> Paying: P20 – new attempt, new key
    Paying --> Failed: retries used up – NeedsAdmin
    PaidOut --> [*]
    Failed --> [*]
```

## 3. Things to look at carefully

**A. Auto-approve timer fires after the customer already approved**
- P16 schedules AutoApproveWork at CompletedAt + AutoApproveAfter (48 h).
- The command does nothing unless the contract is still WorkCompleted (D-041).
- Customer approve and timer at the same moment: rowversion on JobContract, only one wins.
- So only one of WorkApproved / WorkAutoApproved is ever raised, and release runs once.

**B. Old timer after a revision**
- Complete (timer 1) → revision → complete again (timer 2). Timer 1 fires while the contract is WorkCompleted again.
- The contract stores `AutoApproveAtUtc`, set at every CompleteWork (D-096).
- AutoApproveWork does nothing before that time, so timer 1 cannot approve the second completion early.

**C. Revision limit**
- RequestRevision only in WorkCompleted and RevisionCount < MaxRevisions (3).
- The 4th request → 409 `JobContract.RevisionLimitReached`. Then the customer can only approve (or wait for auto-approve).
- RevisionCount never goes down. The limit is read from config at the moment of the request.

**D. Release reads the escrow, not the contract (D-089)**
- ReleaseEscrowFunds needs: contract WorkApproved, escrow Funded, escrow amount = contract price.
- Already Released → does nothing (sent twice is harmless).
- Anything else → no money moves, the Admins are emailed (D-088), no retry (same as MarkContractFunded, D-079).
- Released is terminal: a new payment attempt, void or refund is refused.

**E. Payout response lost – paid twice?**
- The Payout row and its key `{EscrowPaymentId}:payout-{n}` are saved before the gateway call (like capture, D-070).
- No answer → the same command runs again after PaymentRetryDelay with the **same key**; the provider pays once.
- One Payout per escrow (unique index), so a duplicate EscrowReleased cannot create a second payout.
- Test with fake outcome `SucceedButResponseLost`: exactly one payout applied.

**F. Payout declined, and the retry limit**
- A definite "no" raises ContractorPayoutFailed; P20 sends PayoutContractor for attempt n+1 (new key: no money moved).
- All retries (no-answer and declined) share one counter, max PayoutMaxRetries (3), so at most 4 calls.
- Then the payout is Failed + NeedsAdmin and every Admin is emailed (D-088).
- After "no answer" we never switch to a new key by ourselves: the Admin must check the provider first.

**G. Fee rounding**
- Fee = round(gross × PlatformFeePercent / 100, 2 decimals, half away from zero). Net = gross − fee.
- So fee + net is always exactly the escrow amount; no cent is lost or created.
- The percent is read once, when the Payout is created, and stored on it; a later config change does not change it.
- Examples tested: 100.00 → 10.00 / 90.00; 0.05 → 0.01 / 0.04; 33.33 → 3.33 / 30.00.

**H. Reviewing twice, or too early**
- Allowed only when the contract is WorkApproved **and** the escrow is Released (owner rule + spec §9).
- One review per side per contract: checked in the handler (409 `Review.AlreadyReviewed`) and by a unique index
  (two requests at once → the second gets 409).
- Only the customer reviews the contractor, only the contractor reviews the customer. Rating 1–5.

**I. Late copy of "funded" after work started**
- MarkContractFunded can run again (outbox retry) after StartWork.
- Today it would see "not AwaitingPayment" and email the Admins by mistake.
- Fix: it does nothing once the contract is Funded or later (D-104).

**J. Daily reconciliation (D-087) knows the new states**
- Contract Funded/WorkStarted/WorkCompleted ↔ escrow Funded; WorkApproved ↔ escrow Released (after the grace period).
- Escrow Released for more than the grace period without a PaidOut or Failed payout → reported.
- A payout stuck in Paying for more than the grace period → reported.

**K. Task marked Completed (D-107)**
- Only a WorkApproved / WorkAutoApproved event of that task's own contract can complete it (the command carries both ids).
- Sent twice → the task is already Completed → nothing happens, no second TaskCompleted.
- A Completed task cannot be published, offered, cancelled or returned to draft (all check the status already).

## 4. New decisions

- D-095 – JobContract statuses WorkStarted, WorkCompleted, WorkApproved (+ flag ApprovedAutomatically). Spec names events, not statuses. StartWork has no time rule (spec has none).
- D-096 – AutoApproveAtUtc is stored on the contract at each CompleteWork. A stale timer from before a revision must not approve.
- D-097 – RequestRevision has no text field; the customer explains in the chat. The spec gives no field.
- D-098 – ReleaseEscrowFunds checks contract and escrow; escrow gets the terminal status Released. Money decisions read EscrowPayment (D-089).
- D-099 – New Payout aggregate (Finance), one per escrow, key `{EscrowPaymentId}:payout-{n}`, capture retry pattern with PayoutMaxRetries. Same rules as D-071/D-073, limit from spec §9.
- D-100 – Fee rounding, and the fee percent fixed at payout creation (rule G). Fee + net must equal the escrow amount.
- D-101 – `IPaymentGateway.PayoutAsync(key, netAmount, contractorProfileId)`; fake setting `PayoutOutcome`. Row 2.25 calls the gateway; real payout accounts come with the real provider (Phase 5).
- D-102 – Reviews need WorkApproved + escrow Released; optional comment, max 1000 characters. Owner rule plus spec §9.
- D-103 – Rating = average of the contractor's reviews (2 decimals), computed in the read model; past jobs = approved contracts. Nothing to keep in sync.
- D-104 – MarkContractFunded does nothing once the contract is past Funded. Avoids a false Admin alert.
- D-105 – Reconciliation extended to the new states (rule J). D-087 asked for it.
- D-106 – Emails: WorkStarted and WorkCompleted (customer); RevisionRequested, WorkApproved/AutoApproved and ContractorPaidOut (contractor); final payout failure (Admins). Spec §12 asks for completion notices.
- D-107 – New TaskItem status Completed (Assigned → Completed). `MarkTaskCompletedPolicy` on WorkApproved / WorkAutoApproved sends System `MarkTaskCompleted(TaskId, JobContractId)` → event `TaskCompleted`; does nothing if already Completed or the contract is not that task's. Owner decision. **⚠ Spec conflict:** status, command, event and policy are not in §7/§8.
- D-108 – Contract read model: payout (gross, fee, net, status) for the contractor only; escrow `Released` for both. The fee is the contractor's business.

## 5. Config

No new `Marketplace` keys. Used (already in appsettings):

| Key | Default | Used for |
| --- | --- | --- |
| `Marketplace:AutoApproveAfter` | 48h | P16 timer |
| `Marketplace:MaxRevisions` | 3 | RequestRevision limit |
| `Marketplace:PlatformFeePercent` | 10 | fee on payout |
| `Marketplace:PayoutMaxRetries` | 3 | payout retries, then Admin |
| `Marketplace:PaymentRetryDelay` | 1 minute | wait before a no-answer payout retry |

New fake setting: `Payments:Fake:PayoutOutcome` = `Succeed` (also `Decline`, `Unavailable`, `SucceedButResponseLost`,
`SucceedButNeverAnswer`).
