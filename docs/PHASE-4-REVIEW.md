# Phase 4 – review document (plan)

Scope: rows 2.4–2.12, 2.18–2.23, policies P12–P15, P17, P18, P21, P22, Admin tools for payments and disputes (spec §13).
Three PRs, built in order, each branch based on the previous one: 4a → 4b → 4c.

_Status: approved by the owner on 2026-11-29, including the two assumptions in D-122 and D-123. Built and merged: 4a (PR #15), 4b (PR #16), 4c (PR #17), brought to `main` together by PR #18 (D-128); every assumption approved on 2026-11-29. The tests are named next to each item. Planning answers from the owner (2026-11-28) are included: suspension keeps
login (D-125), RepostTask goes to Draft (D-116), discount credit is issued and shown only (D-115), StartWork reminder
(D-114)._

## 1. Endpoints

**4a – Admin payment tools (Admin only)**
- GET /api/admin/payment-issues?page=&pageSize= – Admin – everything that needs a person: escrow waiting for confirmation
  past PaymentConfirmationMaxDuration (capture or authorization), void or refund failed for good, payout Failed.
- GET /api/admin/escrow-payments/{id} · GET /api/admin/payouts/{id} – Admin – amounts, status, every gateway call (key,
  outcome, reference, failure code, time), last gateway answer, every Admin action.
- POST /api/admin/escrow-payments/{id}/check-gateway · /api/admin/payouts/{id}/check-gateway – Admin – ask the provider
  now about the stuck operation's own key. Stores and returns the answer; changes no money state.
- POST /api/admin/escrow-payments/{id}/record-result · /api/admin/payouts/{id}/record-result – Admin – body
  `result` (Succeeded | DidNotHappen), `providerReference` (optional), `note` (required). Only while NeedsAdmin.

**4b – Cancellation after funding, no-show**
- POST /api/job-contracts/{id}/cancel – customer of the contract – 2.4 CancelTask (only Funded).
- POST /api/job-contracts/{id}/withdraw – contractor of the contract – 2.5 WithdrawFromTask (only Funded).
- POST /api/tasks/{id}/repost – customer (owner) – 2.12 RepostTask: Closed → Draft.
- GET /api/wallet/me – Customer – read model "Discount credit balance".
- GET /api/job-contracts/{id} – both parties – adds cancellation (who, when, fee, refund) and no-show time.
- System only: MarkContractorNoShow (2.6), RefundEscrowMinusCancellationFee (2.7), RefundEscrowInFull (2.8, new triggers),
  IssueDiscountCredit (2.10), CloseTask (2.11), StartWork reminder (D-114).

**4c – Reject, dispute, ruling, penalties**
- POST /api/job-contracts/{id}/reject-work – customer – 2.18 RejectWork (only WorkCompleted).
- POST /api/job-contracts/{id}/dispute – customer or contractor – 2.19 RaiseDispute; body `text`, `evidenceUrls`.
- POST /api/disputes/{id}/evidence – either party – add text + URLs while the dispute is open.
- GET /api/disputes/{id} – either party – dispute, evidence, outcome.
- GET /api/admin/disputes?status=Open&page= – Admin – read model "Open disputes with evidence and chat".
- GET /api/admin/disputes/{id} (+ /chat?page=) – Admin – evidence, contract, escrow, the parties' chat.
- POST /api/admin/disputes/{id}/resolve – Admin – 2.22; body `outcome` (ForContractor | ForCustomer | WithSplit),
  `contractorPercent` (1–99, split only), `note`.
- POST /api/admin/contractor-profiles/{id}/lift-suspension – Admin – lift a suspension.
- POST /api/admin/job-contracts/{id}/cancel – Admin – cancel a contract of a suspended contractor; full refund.
- GET /api/contractor-profiles/me – contractor – adds penalty count, last level, open fine amount, suspended.
- System only: FreezeEscrow (2.20), MarkContractDisputed (2.21), SplitEscrowFunds (2.23), PenalizeContractor (2.9),
  OpenContractorFine, CancelContractForSuspension.

Wrong person → 403, wrong state → 409, bad input → 400, a change at the same moment → 409 (rowversion).

## 2. State flow

JobContract (Phase 4 part; `Disputed` is the §6 "disputed flag" as a status):

```mermaid
stateDiagram-v2
    direction LR
    Funded --> CancelledByCustomer: CancelTask (4b)
    Funded --> CancelledByContractor: WithdrawFromTask (4b)
    Funded --> ContractorNoShow: MarkContractorNoShow – P12 (4b)
    Funded --> CancelledForSuspension: suspension sweep / Admin (4c)
    Funded --> WorkStarted: StartWork
    WorkStarted --> CancelledForSuspension: Admin (4c)
    WorkStarted --> WorkCompleted: CompleteWork
    WorkCompleted --> WorkApproved: Approve / AutoApprove
    WorkCompleted --> WorkRejected: RejectWork (4c)
    WorkCompleted --> Disputed: RaiseDispute (4c)
    WorkRejected --> Disputed: RaiseDispute before window end
    Disputed --> DisputeResolved: ResolveDispute (Admin)
```

WorkRejected with no dispute by the window end is final (refund, P17). Task after the end: Closed (customer cancel,
contractor cancel, no-show, rejection stands, customer wins, split), Completed (contractor wins), Draft (suspension).

EscrowPayment and Payout (Phase 4 part):

```mermaid
stateDiagram-v2
    direction LR
    Funded --> Refunding: full (P14, P17, suspension) / minus fee (P13)
    Funded --> Frozen: FreezeEscrow (P18)
    Frozen --> Released: contractor wins (P19)
    Frozen --> Refunding: customer wins (P14) / split (P21)
    Refunding --> Refunded: full
    Refunding --> PartiallyRefunded: minus fee – fee paid out (P20)
    Refunding --> Split: customer part back – contractor part paid out (P20)
    Refunding --> RefundFailed: declined / no answer – NeedsAdmin
    RefundFailed --> Refunding: Admin "did not happen" – new key (4a)
    RefundFailed --> Refunded: Admin "succeeded" (or PartiallyRefunded / Split)
```

Admin (4a) also settles: AwaitingConfirmation (capture) and unconfirmed authorization → Funded / FundingFailed /
AuthorizationFailed; VoidFailed → Voided, or Voiding with a new key; payout Failed → PaidOut, or Paying with a new key.

Dispute (DisputeTicket):

```mermaid
stateDiagram-v2
    direction LR
    [*] --> Open: RaiseDispute – one per contract
    Open --> Open: AddDisputeEvidence
    Open --> ResolvedForContractor: Admin
    Open --> ResolvedForCustomer: Admin
    Open --> ResolvedWithSplit: Admin (contractor %)
```

Penalty (one per contract) and fine:

```mermaid
stateDiagram-v2
    direction LR
    [*] --> Warning: PenaltyCount = 1
    [*] --> Fine: count 2–5
    [*] --> Suspension: count ≥ 6
    Fine --> FineOpen
    FineOpen --> FinePartlyPaid: taken from a payout
    FinePartlyPaid --> FinePaid: taken from a payout
    FineOpen --> FinePaid: taken from a payout
    Suspension --> Lifted: Admin
```

## 3. Things to look at carefully

**4a**
- A. Two Admins, or an Admin and a background job, on the same item: rowversion on EscrowPayment / Payout; record-result
  only while NeedsAdmin, the second one → 409.
  Tests: `A_Two_Admin_results_at_the_same_moment_only_one_counts`, `A_Two_Admin_results_for_one_payout_at_the_same_moment_only_one_counts`,
  `Given_result_already_recorded_When_Admin_records_again_Then_NotWaitingForAdmin` (4 cases),
  `Given_payout_not_failed_When_Admin_records_a_result_Then_NotWaitingForAdmin`.
- B. A new key only after "did not happen" (void `void-{a}-{n}`, refund `refund-{a}-{n}`, payout attempt + 1). "Succeeded"
  never calls the gateway; "check" never changes state.
  Tests: `B_A_failed_payout_gets_a_new_key_only_after_did_not_happen_and_is_then_paid_once`,
  `B_Admin_succeeded_settles_a_failed_payout_without_calling_the_gateway`,
  `B_Admin_records_a_failed_void_as_did_not_happen_and_it_is_voided_with_a_new_key`,
  `Given_void_failed_When_Admin_records_did_not_happen_Then_void_starts_again_with_a_new_key`,
  `Given_refund_failed_When_Admin_records_did_not_happen_Then_refund_starts_again_with_a_new_key`,
  `Given_payout_failed_When_Admin_records_did_not_happen_Then_next_attempt_has_a_new_key_and_fresh_retries`.
- C. Admin records "capture succeeded" for a hire that was cancelled meanwhile → refund, under the contract payment lock
  (D-074), same as ConfirmEscrowCapture.
  Tests: `C_Admin_confirms_a_capture_after_the_hire_was_cancelled_and_the_money_is_refunded`,
  `C_Admin_confirms_a_timed_out_capture_and_the_contract_is_funded`,
  `Given_capture_timed_out_When_Admin_records_succeeded_and_hire_cancelled_Then_refund_starts`.
- Also: timed-out authorizations (`Admin_records_that_a_timed_out_authorization_did_not_happen_and_the_payment_is_unlocked`,
  `..._succeeded_and_its_hold_is_voided`), Admin only + input checks (`Payment_tools_are_for_Admins_only_and_check_their_input_and_state`),
  audit of normal calls (`Every_gateway_call_is_in_the_audit_log_with_its_key_and_answer`). Domain class `AdminPaymentResultTests`.

**4b**
- D. Cancel vs StartWork at the same moment: rowversion on JobContract, one wins; cancel after StartWork → 409.
  Tests: `D_Cancel_and_StartWork_at_the_same_moment_only_one_wins` (3 runs), `D_Cancel_after_StartWork_is_refused`,
  `Given_work_started_When_CancelTask_or_WithdrawFromTask_Then_WorkAlreadyStarted`,
  `Given_cancelled_When_StartWork_Then_NotFunded_and_nothing_changes`.
- E. The fee is decided by the cancel time carried in the event, not by when the refund runs. Exactly ScheduledDate −
  CancellationFreeBefore is free. fee + refund = escrow amount; fee 0 → plain full refund.
  Built: the cancel time is stored on the contract (`CancelledAtUtc`) and read by the refund.
  Tests: `E_The_fee_is_decided_by_the_cancel_time_even_when_the_refund_runs_late`,
  `Given_cancel_time_When_fee_is_computed_Then_free_before_the_limit_and_rounded_to_cents` (8 cases, incl. exactly 24 h),
  `Given_late_cancel_When_refund_minus_fee_succeeds_Then_both_events_and_parts_add_up`,
  `Given_early_cancel_When_refund_minus_fee_succeeds_Then_plain_EscrowRefunded`,
  `Given_fee_of_the_whole_amount_When_refund_minus_fee_begins_Then_partially_refunded_at_once`.
- F. No-show timer: `NoShowAtUtc` = max(ScheduledDate, funded time) + NoShowGracePeriod, stored on the contract. Before
  it, or after StartWork / cancel → nothing. P12 starts on ContractMarkedFunded, so the timer never meets an unfunded copy.
  The StartWork reminder at ScheduledDate is sent only while still Funded, once (a late or repeated timer sends nothing).
  Tests: `F_No_show_timer_waits_for_the_grace_period_and_does_nothing_after_StartWork`,
  `F_A_contract_funded_after_its_date_still_gets_the_full_grace_period_and_one_reminder`,
  `Given_state_moved_on_When_MarkContractorNoShow_Then_nothing_happens`,
  `Given_funded_after_the_scheduled_date_Then_NoShowAtUtc_counts_from_the_funding`,
  `Given_funded_at_the_scheduled_date_When_reminded_Then_StartWorkReminderDue_once`,
  `Given_too_early_or_work_started_When_reminded_Then_no_reminder`, `P12_*` (2 tests).
- G. Duplicates (outbox): refund, credit, close task and penalty each happen once (state checks + unique per contract).
  Tests: `G_Refund_credit_and_close_happen_once_when_the_commands_run_twice`,
  `G_A_refund_is_never_started_for_a_contract_whose_cause_does_not_hold`,
  `Given_refund_in_progress_or_done_When_begun_again_Then_resume_or_nothing`,
  `Given_credit_for_the_contract_When_issued_again_Then_nothing_happens`,
  `Given_closed_task_or_another_contract_When_CloseTask_Then_nothing_happens` (the penalty follows in 4c, item O).
- H. A failed refund goes to the 4a list; the fee's payout starts only after the partial refund succeeded.
  Tests: `H_A_declined_partial_refund_waits_for_an_Admin_and_the_fee_is_paid_only_after_it`,
  `Given_partial_refund_declined_When_Admin_records_succeeded_Then_PartiallyRefunded_with_the_same_parts`.
- Also: `Contractor_withdrawal_refunds_in_full_and_closes_the_task`, `Cancel_and_withdraw_are_only_for_the_right_party_and_state`,
  reconciliation `R_Reconciliation_reports_an_ended_contract_whose_refund_did_not_start_and_parts_that_do_not_add_up`, policies
  `Phase4bPolicyTests` (P12–P15, P20, P22), domain classes `JobContractCancellationTests`, `EscrowRefundTests`,
  `CustomerWalletTests`, `TaskCloseTests`.

**4c**
- I. Reject vs auto-approve at the same moment: rowversion; auto-approve after reject → nothing; reject after → 409.
  Tests: `I_Reject_and_auto_approve_at_the_same_moment_only_one_wins` (3 runs),
  `I_The_auto_approve_timer_after_a_rejection_does_nothing_and_reject_after_approval_is_refused`,
  `Given_rejected_When_the_old_auto_approve_timer_fires_Then_nothing_happens`,
  `Given_approved_or_not_completed_When_RejectWork_Then_WorkNotCompleted`.
- J. Dispute vs the P17 refund at the window end: both run under the contract payment lock; dispute at/after the end →
  409; the refund never starts for a Disputed contract.
  Tests: `J_A_dispute_inside_the_window_stops_the_refund_at_the_window_end`,
  `J_A_dispute_and_the_refund_at_the_same_moment_never_both_happen` (3 runs),
  `A_rejection_without_a_dispute_refunds_in_full_without_penalty_and_closes_the_task` (D-119, incl. the dispute after the end),
  `Given_rejected_and_the_window_over_When_dispute_Then_DisputeWindowClosed`,
  `Given_rejected_When_the_window_ends_Then_the_rejection_stands_and_a_full_refund_is_due`.
- K. Dispute vs approve / auto-approve: RaiseDispute sets the contract Disputed in the same transaction; rowversion.
  Tests: `K_After_a_dispute_neither_approval_nor_the_timer_releases_the_money`,
  `K_Approve_and_dispute_at_the_same_moment_only_one_wins` (3 runs),
  `Given_disputed_When_approved_auto_approved_or_revision_Then_refused_or_nothing`.
- L. Second dispute, or a dispute after the ruling → 409 (unique index on contract); two Admin rulings → one wins.
  Tests: `L_One_dispute_per_contract_and_one_ruling` (two disputes and two rulings at the same moment),
  `Given_resolved_dispute_When_resolved_again_or_evidence_added_Then_NotOpen`,
  `Given_disputed_or_resolved_When_MarkContractDisputed_again_Then_nothing_happens`.
- M. Ruling before FreezeEscrow ran (outbox lag): the ruling's money commands accept Funded or Frozen; a late FreezeEscrow
  for a resolved dispute does nothing.
  Tests: `M_A_ruling_before_the_escrow_was_frozen_still_moves_the_money_and_the_late_freeze_does_nothing`,
  `Given_frozen_or_still_funded_When_a_ruling_moves_the_money_Then_allowed`,
  `Given_frozen_When_released_or_refunded_without_a_ruling_Then_refused` (§9).
- N. Split money: contractor part = round(amount × % / 100, 2, half away from zero), customer part = amount − contractor
  part, so they add up exactly; platform fee only on the contractor part (D-100); a part of 0.00 skips its call.
  Tests: `N_A_split_of_33_33_at_50_percent_adds_up_and_the_fee_is_only_on_the_contractor_part`,
  `Given_split_percent_When_split_succeeds_Then_parts_are_rounded_and_add_up` (5 cases),
  `Given_split_whose_customer_part_is_zero_When_begun_Then_split_at_once`,
  `Given_split_whose_contractor_part_is_zero_Then_no_payout_amount`,
  `P20_EscrowSplit_pays_the_contractor_part_and_nothing_for_a_zero_part`,
  `N_A_ruling_for_the_customer_refunds_in_full_penalizes_and_closes_the_task_which_can_be_reposted`.
- O. Same contract penalized twice → one penalty (unique index + check). Two contracts penalized at the same moment →
  rowversion on ContractorProfile, the count stays right.
  Tests: `O_The_same_contract_never_creates_two_penalties_and_two_contracts_at_once_both_count`,
  `O_A_contract_without_the_contractors_fault_gives_no_penalty`,
  `Given_penalty_for_a_contract_When_penalized_again_for_it_Then_nothing_happens`,
  `Given_penalties_When_they_add_up_Then_warning_then_fines_then_suspension`,
  `Given_suspension_When_lifted_Then_available_again_and_the_next_penalty_suspends_again` (D-123).
- P. Fines: two payouts for one contractor at the same moment take the fine once (per-contractor lock). Fee first, then
  fine; the payout never goes below 0; net 0 → paid with no gateway call.
  Tests: `P_Two_payouts_at_the_same_moment_take_an_open_fine_once`,
  `P_A_fine_larger_than_the_payout_leaves_it_at_zero_with_no_gateway_call_and_shows_the_rest_open`,
  `Given_payout_When_fines_are_deducted_Then_fee_plus_fines_plus_net_equal_gross_and_never_below_zero`,
  `Given_fines_take_everything_When_completed_without_transfer_Then_paid_out_with_no_gateway_reference`,
  `Given_open_fine_When_collected_from_payouts_Then_never_more_than_open_and_paid_at_the_end`.
- Q. Suspension sweep vs StartWork at the same moment: rowversion, a started contract is kept. Keep-window boundary.
  A payment that lands after suspension is cancelled by the same rule.
  Tests: `Q_A_StartWork_at_the_same_moment_as_the_sweep_is_kept_or_refunded_never_both` (3 runs),
  `Q_Suspension_cancels_far_funded_jobs_keeps_started_and_near_ones_and_blocks_only_new_work` (keep window, login kept,
  no payment / offer / accept, Admin cancel and lift), `Q_A_payment_that_lands_after_the_suspension_is_cancelled_by_the_same_rule`,
  `Given_contract_after_funding_When_cancelled_for_suspension_Then_full_refund_due_and_not_active`.
- R. Reconciliation (D-087) knows the new states: Frozen ↔ open dispute, ended contract ↔ escrow still Funded, Split /
  PartiallyRefunded ↔ payout of the contractor part, refund + contractor part = amount.
  Tests: `R_Reconciliation_reports_a_frozen_escrow_without_a_dispute_and_a_ruling_whose_money_did_not_move`,
  `R_Reconciliation_reports_an_ended_contract_whose_refund_did_not_start_and_parts_that_do_not_add_up` (4b).
- Also: `Dispute_endpoints_check_the_party_the_state_and_the_input`, policies `Phase4cPolicyTests` (P14 penalty, P17–P22,
  fine and suspension policies), domain classes `JobContractDisputeTests`, `EscrowDisputeTests`, `ContractorPenaltyTests`.

End-to-end, one per part:
- 4a – refund fails → listed → Admin checks → "did not happen" → refunded with a new key → audit shows who and when.
  Test: `Done_4a_a_failed_refund_is_listed_checked_and_refunded_with_a_new_key_after_did_not_happen`.
- 4b – late customer cancel → fee paid to the contractor, rest refunded; no-show → full refund, credit, task Closed, repost.
  Test: `Done_4b_late_cancel_pays_the_fee_to_the_contractor_and_a_no_show_refunds_credits_closes_and_reposts`.
- 4c – reject → contractor disputes → Admin splits 70 % → customer part refunded, contractor paid minus fee and open fine.
  Test: `Done_4c_reject_dispute_split_refunds_the_customer_part_and_pays_the_contractor_minus_fee_and_fine`.

## 4. Decisions (details go in DECISIONS.md)

- D-109 – 4a issue list: escrow NeedsAdmin (unconfirmed capture or authorization, VoidFailed, RefundFailed) and payout
  Failed. Newest first, paged.
- D-110 – Payment audit log: one row per gateway call and per Admin action (who, when, key, answer, note). Built: a gateway
  call is written at once in its own save (so it is kept even if saving the result fails); an Admin action is saved in the
  same transaction as its change (see DECISIONS.md).
- D-111 – "Check the gateway" asks GetOperationStatusAsync with the stuck operation's key and stores the answer. No state change.
- D-112 – "Record the result": Succeeded → the normal success step for that operation. DidNotHappen → the normal failure
  step, and for void / refund / payout one new attempt with a new key. NeedsAdmin is cleared. No new key any other way.
- D-113 – Owner rule 9: CancelTask / WithdrawFromTask only while Funded. Free if ScheduledDate − cancel time ≥
  CancellationFreeBefore, else fee = CancellationFeePercent of the amount (D-100 rounding). The fee goes to the contractor
  as a payout (platform fee taken from it, §15), the rest is refunded. Contractor cancel: full refund + penalty.
  **⚠ Spec conflict:** §9 allows cancel until WorkCompleted. Before funding: 409 (no cancel; P10 handles unpaid hires).
- D-114 – Owner rule 3: no-show only by the P12 timer (System, no endpoint), only while Funded and from NoShowAtUtc
  (item F). P12 listens to ContractMarkedFunded. **⚠ Spec conflict (possible):** §8 says EscrowFunded.
  Owner addition: at ScheduledDate the contractor is emailed a reminder to press StartWork (timer from the same policy;
  sent only if the contract is still Funded when it fires, at most once), so a contractor who is there but forgot is not
  marked no-show. A contract funded after ScheduledDate gets the reminder at once.
- D-115 – Owner choice: CustomerWallet issues NoShowDiscountCreditAmount once per contract and shows the balance. It is
  not spent on payments yet (open item).
- D-116 – Owner choice: every end without approval closes the task (Closed). RepostTask: Closed → Draft, event
  TaskReposted. P22 also on customer cancel, rejection stands (timer at window end), customer wins and split.
  **⚠ Spec conflict:** 2.12 says TaskPublished; P22 lists only contractor cancel and no-show.
- D-117 – New JobContract statuses (diagram above). Ended statuses are not active (the contractor loses the address).
- D-118 – EscrowPayment: Frozen, PartiallyRefunded, Split; Refunding stores refund amount and contractor part. P20 also
  pays the contractor part of EscrowPartiallyRefunded. **⚠ Spec conflict (possible):** P20 lists Released and Split only.
- D-119 – Owner rule 1: no dispute by the window end → full refund, no penalty, task Closed.
- D-120 – Owner rule 2: RejectWork moves the contract to WorkRejected, so the old auto-approve timer does nothing.
- D-121 – Owner rule 4: both sides; one dispute per contract ever; from WorkCompleted, or from WorkRejected before the
  window ends. Evidence = text + http(s) URLs, the other side may add evidence while Open. Admin reads the chat. RaiseDispute
  marks the contract Disputed in the same transaction; P18's MarkContractDisputed then does nothing.
  **⚠ Spec conflict (possible):** the contract change comes from RaiseDispute, not only from P18.
- D-122 – Owner rule 5: the three rulings; the contract becomes DisputeResolved in the ruling transaction (no own event,
  like D-035). Contractor wins → release, payout, task Completed. Customer wins → full refund, penalty, task Closed.
  Split → money per item N, no penalty, task Closed. **Assumption:** no reviews after a dispute (D-102 unchanged).
- D-123 – Owner rule 6: penalties stored per contract (unique JobContractId); rowversion on ContractorProfile; ladder from
  config; a penalty after a lifted suspension (7th+) suspends again.
- D-124 – Owner rule 7: ContractorFined → OpenContractorFine (Finance). The open fine is taken at payout creation, oldest
  first, after the platform fee, under a per-contractor lock; never below 0; shown as an open amount on the profile. A fine
  taken from a payout that later fails stays paid (the platform kept the money). **⚠ Spec conflict:** command not in §7.
- D-125 – Owner rule 8 + planning answer: account_valid stays true while suspended. **⚠ Spec conflict** (§9, D-011).
  Blocked: direct offers to him, bids, accepting offers / counters / bids with him, matching, paying a hire with him.
  Kept: started work, or ScheduledDate ≤ suspension time + SuspensionKeepWindow. Others: CancelContractForSuspension
  → full refund, no fee, no penalty, task → Draft, customer emailed. Same for an Admin cancel (any of his contracts
  before approval, not disputed). Only an Admin lifts it (ContractorSuspensionLifted; PenaltyCount is never reset).
- D-126 – Emails: StartWork reminder at ScheduledDate (contractor, D-114), cancellations and no-show (both sides),
  rejection with the dispute deadline (contractor), dispute raised (other side + Admins), ruling (both), penalty and lift
  (contractor), credit (customer), suspension cancel (customer).
- D-127 – Reconciliation extended (item R).

## 5. Config

| Key | Default | Used for |
| --- | --- | --- |
| `Marketplace:CancellationFreeBefore` | 24h | free cancellation |
| `Marketplace:CancellationFeePercent` | 10 | late customer cancel |
| `Marketplace:NoShowGracePeriod` | 2h | P12 timer |
| `Marketplace:NoShowDiscountCreditAmount` | 50 | P15 credit |
| `Marketplace:DisputeWindowAfterRejection` | 48h | P17 timer, dispute deadline |
| `Marketplace:ContractorFineAmount` | 50 | fine per penalty 2–5 |
| `Marketplace:PenaltyLadder` | 1 / 2–5 / 6 | warning / fine / suspension |
| `Marketplace:PlatformFeePercent`, `PaymentRetryDelay`, `PaymentMaxRetries`, `PayoutMaxRetries` | as before | refunds, payouts |
| `Marketplace:SuspensionKeepWindow` (**new**, ⚠ not in §10) | 24h | contracts kept after suspension |
