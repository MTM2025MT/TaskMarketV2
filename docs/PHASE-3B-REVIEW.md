# Phase 3b – review document (as built)

Scope: rows 2.13–2.17 and 2.24–2.27, policies P16, P19, P20 (spec §13, D-069).
Not in scope (Phase 4): cancel after funding, no-show, reject, dispute, penalties, Admin payment tools.

_Status: approved by the owner on 2026-11-27 (with the D-107 change), then built on branch `phase-3b`. This file now
describes the code. Test classes: domain `JobContractWorkTests`, `ReviewTests`, `EscrowReleaseTests`, `PayoutTests`,
`TaskCompletionTests`; integration `WorkFlowTests` (Execution folder); policies `Phase3bPolicyTests`._

## 1. Endpoints

- POST /api/job-contracts/{id}/start-work – contractor of the contract – 2.13 StartWork: Funded → WorkStarted.
- POST /api/job-contracts/{id}/complete-work – contractor of the contract – 2.14 CompleteWork: WorkStarted → WorkCompleted; starts the auto-approve timer (P16).
- POST /api/job-contracts/{id}/approve-work – customer of the contract – 2.15 ApproveWork: WorkCompleted → WorkApproved; release, payout and task Completed follow.
- POST /api/job-contracts/{id}/request-revision – customer of the contract – 2.17 RequestRevision: WorkCompleted → WorkStarted, at most MaxRevisions times.
- POST /api/job-contracts/{id}/review-contractor – customer of the contract – 2.26 ReviewContractor: body `rating` (1–5), optional `comment` (max 1000).
- POST /api/job-contracts/{id}/review-customer – contractor of the contract – 2.27 ReviewCustomer: same body.
- GET /api/job-contracts/{id} and /mine – both parties – now also: work times, revision count, reviews, escrow `Released`, payout (contractor only).
- GET /api/contractors and /api/contractors/{id} – Customer – now with rating, review count and past jobs (D-103).

System commands, never endpoints: AutoApproveWork (2.16), ReleaseEscrowFunds (2.24), PayoutContractor (2.25),
MarkTaskCompleted (D-107). GET /api/tasks/mine and /api/tasks/{id} show the task status `Completed`.
Wrong person → 403, wrong state → 409, bad rating → 400.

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

## 3. Things to look at carefully (with their tests)

**A. Auto-approve timer fires after the customer already approved**
- P16 schedules AutoApproveWork at `AutoApproveAtUtc` (completion + 48 h). The command does nothing unless still WorkCompleted.
- Approve and timer at the same moment: rowversion on JobContract; the second save fails, the retried timer then does nothing.
- Tests: `Given_customer_already_approved_When_AutoApproveWork_Then_nothing_happens`,
  `A_Auto_approve_timer_after_the_customer_approved_does_nothing`, `A_Customer_approval_and_timer_at_the_same_moment_only_one_wins`,
  `A_Silent_customer_work_is_auto_approved_released_and_paid_out`, `P16_WorkCompleted_schedules_AutoApproveWork_at_the_completion_deadline`.

**B. Old timer after a revision**
- `AutoApproveAtUtc` is set at every CompleteWork and cleared on revision (D-096); AutoApproveWork does nothing before it.
- Tests: `Given_timer_of_an_earlier_completion_When_AutoApproveWork_Then_nothing_happens_until_the_new_deadline`,
  `Given_work_sent_back_for_revision_When_AutoApproveWork_Then_nothing_happens`,
  `B_Timer_of_the_first_completion_does_not_approve_the_second_completion_early`.

**C. Revision limit**
- Only in WorkCompleted and RevisionCount < MaxRevisions (3); the 4th → 409 `JobContract.RevisionLimitReached`; approve still works.
- Tests: `Given_MaxRevisions_reached_When_RequestRevision_Then_RevisionLimitReached_and_approve_still_works`,
  `C_After_MaxRevisions_the_customer_can_only_approve`.

**D. Release reads the escrow, not the contract (D-089, D-098)**
- Needs contract WorkApproved and escrow of this contract, Funded, no NeedsAdmin, amount = price. Already Released → nothing.
- Anything else → no money moves, Admins emailed (`ReleaseRefused`), no retry. Released refuses a new payment, void and refund.
- Tests: `EscrowReleaseTests` (5 tests), `D_Release_sent_twice_releases_once`,
  `D_Release_is_refused_when_the_escrow_does_not_hold_the_contract_price_and_Admins_are_alerted`,
  `D_Release_does_nothing_for_a_contract_whose_work_is_not_approved`, `D_A_released_escrow_cannot_be_paid_again`,
  `P19_WorkApproved_and_WorkAutoApproved_send_ReleaseEscrowFunds`.

**E. Payout response lost – paid twice?**
- The Payout row and key `{EscrowPaymentId}:payout-{n}` are saved before the call. No answer → same command, same key, after
  PaymentRetryDelay. One Payout per escrow (unique index).
- Tests: `Given_no_answer_When_retries_remain_Then_retry_with_the_same_key`,
  `E_Payout_with_a_lost_response_is_retried_with_the_same_key_and_pays_once` (fake `SucceedButResponseLost`: one payment).

**F. Payout declined, and the retry limit**
- A definite "no" → ContractorPayoutFailed → P20 sends attempt n+1 (new key) at once. No-answer and refusals share one
  counter: at most PayoutMaxRetries (3) retries = 4 calls; then Failed + NeedsAdmin + Admin email. No new key after "no answer".
- Tests: `Given_refusal_When_retries_remain_Then_ContractorPayoutFailed_and_next_attempt_has_a_new_key`,
  `Given_mixed_failures_Then_the_payout_fails_after_max_retries_in_total`,
  `Given_no_answer_after_max_retries_Then_Failed_NeedsAdmin_and_final_event`,
  `F_Declined_payout_is_retried_with_a_new_key_and_then_succeeds`,
  `F_Payout_declined_every_time_stops_after_PayoutMaxRetries_and_alerts_Admins`,
  `F_Payout_that_never_answers_keeps_its_key_and_then_alerts_Admins`, `P20_*` (2 tests).

**G. Fee rounding**
- Fee = round(gross × PlatformFeePercent / 100, 2, half away from zero); net = gross − fee; percent stored on the Payout.
- Tests: `Given_gross_and_percent_When_created_Then_fee_is_rounded_and_fee_plus_net_equals_gross` (7 cases:
  100.00, 0.05, 33.33, 0.15, 99.99 at 12.5 %, 0 %, 100 %), `G_Fee_is_rounded_to_cents_and_fee_plus_net_equal_the_released_amount`.

**H. Reviewing twice, or too early**
- Needs contract WorkApproved **and** escrow Released. Once per side: handler check (409 `Review.AlreadyReviewed`) + unique
  index (requests at the same moment → one 200, the rest 409). Only the own side; rating 1–5.
- Tests: `ReviewTests` (6 tests), `H_Reviews_need_approved_and_released_work`, `H_Each_side_reviews_once_and_only_its_own_side`,
  `H_Two_reviews_of_the_same_side_at_the_same_moment_save_only_one`.

**I. Late copy of "funded" after work started**
- MarkContractFunded succeeds without change once the contract is Funded or later (D-104): no false Admin alert.
- Tests: `Given_work_started_When_MarkFunded_again_Then_nothing_happens_and_no_error`,
  `I_MarkContractFunded_after_work_started_does_nothing_and_alerts_nobody`.

**J. Daily reconciliation (D-087) knows the new states (D-105)**
- Working contract ↔ Funded escrow; WorkApproved ↔ Released (Funded allowed within the grace period); Released escrow ↔
  approved contract and a payout of its amount; payout stuck in Paying / Declined → reported.
- Test: `J_Reconciliation_checks_work_release_and_payout_states`.

**K. Task marked Completed (D-107)**
- Acts only for the task's own contract **and** only when that contract is WorkApproved (the handler reads it). Twice → nothing.
- A Completed task cannot be published, offered, cancelled, hired or returned to draft.
- Tests: `TaskCompletionTests` (4 tests), `K_Approved_work_completes_the_task_once_and_the_task_is_then_closed`,
  `K_A_task_whose_work_is_not_approved_stays_Assigned`, `D107_WorkApproved_and_WorkAutoApproved_send_MarkTaskCompleted`.

**Spec "done" (end to end, no database edits):** `Done_a_task_goes_from_draft_to_both_reviews_with_no_database_edits`
(draft → offer → hire → pay → start → complete → approve → release → payout → both reviews → rating and past job shown).

## 4. Decisions (details in DECISIONS.md)

- D-095 – JobContract statuses WorkStarted, WorkCompleted, WorkApproved (+ ApprovedAutomatically). StartWork has no time rule.
- D-096 – AutoApproveAtUtc stored on the contract at each CompleteWork, so a stale timer cannot approve.
- D-097 – RequestRevision has no text (use the chat); MaxRevisions read at request time.
- D-098 – ReleaseEscrowFunds checks contract and escrow; Released is terminal; refusal alerts the Admins.
- D-099 – Payout aggregate, key `{EscrowPaymentId}:payout-{n}`, one retry counter (PayoutMaxRetries), then NeedsAdmin.
- D-100 – Fee rounding half away from zero; percent fixed at payout creation.
- D-101 – `IPaymentGateway.PayoutAsync(key, net, contractorProfileId)`; fake setting `PayoutOutcome`.
- D-102 – Reviews need WorkApproved + escrow Released; comment max 1000; one per side.
- D-103 – Rating, review count and past jobs (max 20) computed in the read model.
- D-104 – MarkContractFunded does nothing after Funded.
- D-105 – Reconciliation extended to the new states.
- D-106 – Emails for start, completion, revision, approval, payout; Admin email for a final payout failure.
- D-107 – Task status Completed via MarkTaskCompletedPolicy. **⚠ Spec conflict** (owner request).
- D-108 – Contract read model: payout for the contractor only; contractor sees escrow Pending / Funded / Released.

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
