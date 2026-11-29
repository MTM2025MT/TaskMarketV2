# TaskMarket – State diagrams

One diagram per aggregate that has a lifecycle. They are drawn from the **code** (the status enums and the methods that
change them in `src/TaskMarket.Domain`), not from the spec or the Event Storming board, so they show what the system really
does today. Where the code differs from the board, the reason is in [DECISIONS.md](DECISIONS.md).

How to read them:

- Labels are the command (spec name) that moves the aggregate; `(Pn)` is the policy that sends a System command.
- `[*]` at the end marks a **terminal** state: nothing moves the aggregate after it.
- A command sent in the wrong state is refused with a domain error (409). A System command or timer that arrives after the
  state moved on does nothing (D-041).

Contents: [ContractorProfile](#contractorprofile) · [TaskItem](#taskitem) · [DirectOffer](#directoffer-negotiation) ·
[Bid](#bid-negotiation) · [JobContract](#jobcontract) · [EscrowPayment](#escrowpayment) · [Payout](#payout) ·
[DisputeTicket](#disputeticket) · [ContractorFine](#contractorfine)

---

## ContractorProfile

`ContractorProfileStatus` + the `IsSuspended` flag (`Identity/ContractorProfile.cs`).

```mermaid
stateDiagram-v2
    [*] --> Submitted : SubmitContractorProfile
    Submitted --> Verified : VerifyContractorIdentity (Admin)
    Submitted --> Rejected : RejectContractorIdentity (Admin, with reason)
    Rejected --> Submitted : SubmitContractorProfile again
    Verified --> Active : ActivateContractor (P2)

    state Active {
        [*] --> Available
        Available --> Available : PenalizeContractor, warning (1st) or fine (2nd to 5th)
        Available --> Suspended : PenalizeContractor, 6th penalty
        Suspended --> Available : LiftContractorSuspension (Admin)
    }
```

- The Admin verifies or rejects; a rejected contractor can resubmit. P2 activates a verified profile, and only an
  Active, not suspended profile is matched to tasks and can receive offers or bid.
- Penalties come from P14 (withdrawal, no-show, dispute lost). The ladder is `Marketplace:PenaltyLadder`; a fine opens a
  `ContractorFine`. A suspension keeps the account usable (D-125) but blocks new work, and its funded jobs outside
  `SuspensionKeepWindow` are cancelled. Only an Admin lifts it; `PenaltyCount` stays.
- No terminal state: a profile lives as long as the account.

---

## TaskItem

`TaskItemStatus` (`Marketplace/TaskItem.cs`).

```mermaid
stateDiagram-v2
    [*] --> Draft : CreateTaskDraft
    Draft --> OfferPending : SendDirectOffer
    Draft --> Published : PublishTask
    Published --> BiddingClosed : CloseBidding (P6 timer, or P8 after a bid is accepted)

    OfferPending --> Assigned : HireContractor (P7)
    Published --> Assigned : HireContractor (P7)
    BiddingClosed --> Assigned : HireContractor (P7)

    OfferPending --> Draft : ReturnTaskToDraft (P9, offer declined, expired or ended)
    BiddingClosed --> Draft : ReturnTaskToDraft (P9, nobody hired)
    Assigned --> Draft : ReturnTaskToDraft (P9, hire cancelled or contractor suspended)

    Draft --> Cancelled : CancelTaskBeforeHire
    OfferPending --> Cancelled : CancelTaskBeforeHire
    Published --> Cancelled : CancelTaskBeforeHire

    Assigned --> Completed : MarkTaskCompleted (work approved or dispute won by contractor)
    Assigned --> Closed : CloseTask (P22)
    Closed --> Draft : RepostTask (Customer)

    Cancelled --> [*]
    Completed --> [*]
```

- The customer drafts, then either sends one direct offer or publishes for bidding. Only a draft with category, city, full
  address and a future date can leave Draft. The task takes the agreed date when a contractor is hired (D-060).
- P22 closes the task when the contract ends without the work being done: customer cancel, contractor withdrawal, no-show,
  a rejection that stands, or a ruling for the customer or with a split. The customer can repost a closed task as a draft.
- Terminal: `Cancelled`, `Completed`.

---

## DirectOffer (Negotiation)

`DirectOfferStatus` (`Marketplace/DirectOffer.cs`, rounds and turn rules in `Marketplace/Negotiation.cs`).

```mermaid
stateDiagram-v2
    [*] --> Sent : SendDirectOffer (Customer)
    Sent --> Accepted : AcceptDirectOffer (Contractor)
    Sent --> Declined : DeclineDirectOffer (Contractor)
    Sent --> Expired : ExpireDirectOffer (P4 timer)
    Sent --> Countered : SubmitCounterOffer
    Countered --> Countered : SubmitCounterOffer or RejectCounterOffer
    Countered --> Accepted : AcceptCounterOffer
    Sent --> NegotiationEnded : EndDirectOfferNegotiation
    Countered --> NegotiationEnded : EndDirectOfferNegotiation

    Accepted --> [*]
    Declined --> [*]
    Expired --> [*]
    NegotiationEnded --> [*]
```

- Accept and Decline apply only to the original, uncountered offer (D-042). A counter is answered only by the side that did
  not send the last round; a rejected counter keeps the negotiation open. P4 expires the offer only if the contractor never
  answered within `OfferResponseTimeout`.
- One open offer per task (filtered unique index). Accepted → P7 hires; the other terminal states → P9 returns the task
  to Draft.
- Terminal: `Accepted`, `Declined`, `Expired`, `NegotiationEnded`.

---

## Bid (Negotiation)

`BidStatus` (`Marketplace/Bid.cs`, same `Negotiation` base as DirectOffer).

```mermaid
stateDiagram-v2
    [*] --> Submitted : SubmitBid (Contractor)
    Submitted --> Accepted : AcceptBid (Customer)
    Submitted --> Countered : SubmitCounterBid
    Countered --> Countered : SubmitCounterBid or RejectCounterBid
    Countered --> Accepted : AcceptCounterBid
    Submitted --> Withdrawn : WithdrawBid (Contractor)
    Countered --> Withdrawn : WithdrawBid (Contractor)
    Submitted --> Rejected : RejectOtherBids (P8)
    Countered --> Rejected : RejectOtherBids (P8)
    Submitted --> NegotiationEnded : EndBidNegotiation
    Countered --> NegotiationEnded : EndBidNegotiation

    Accepted --> [*]
    Withdrawn --> [*]
    Rejected --> [*]
    NegotiationEnded --> [*]
```

- Bids are accepted only while the task is Published and in the same bidding round. One bid per contractor per round
  and one accepted bid per round (filtered unique indexes).
- Accepting a bid (or a counter-bid) triggers P7 (hire) and P8 (reject every other open bid and close bidding).
  Cancelling the task before hire also closes open bids (D-051).
- Terminal: `Accepted`, `Withdrawn`, `Rejected`, `NegotiationEnded`.

---

## JobContract

`JobContractStatus` (`Execution/JobContract.cs`).

```mermaid
stateDiagram-v2
    [*] --> AwaitingPayment : HireContractor (P7)
    AwaitingPayment --> Funded : MarkContractFunded (on EscrowFunded)
    AwaitingPayment --> HireCancelled : CancelHire (P10 timer, or payment still unconfirmed)

    Funded --> WorkStarted : StartWork (Contractor)
    Funded --> CancelledByCustomer : CancelTask (Customer)
    Funded --> CancelledByContractor : WithdrawFromTask (Contractor)
    Funded --> ContractorNoShow : MarkContractorNoShow (P12 timer)

    WorkStarted --> WorkCompleted : CompleteWork (Contractor)
    WorkCompleted --> WorkStarted : RequestRevision (max MaxRevisions)
    WorkCompleted --> WorkApproved : ApproveWork, or AutoApproveWork (P16 timer)
    WorkCompleted --> WorkRejected : RejectWork (Customer)
    WorkCompleted --> Disputed : RaiseDispute
    WorkRejected --> Disputed : RaiseDispute (inside the dispute window)
    Disputed --> DisputeResolved : ResolveDispute (Admin)

    Funded --> CancelledForSuspension : contractor suspended (sweep or Admin)
    WorkStarted --> CancelledForSuspension : Admin cancel
    WorkCompleted --> CancelledForSuspension : Admin cancel

    HireCancelled --> [*]
    WorkApproved --> [*]
    CancelledByCustomer --> [*]
    CancelledByContractor --> [*]
    ContractorNoShow --> [*]
    DisputeResolved --> [*]
    CancelledForSuspension --> [*]
```

- The contract's `Funded` is a copy for workflow decisions; `MarkContractFunded` refuses it unless the escrow of this
  contract is funded with exactly the price (D-079, D-089). Cancel and withdraw are allowed only while `Funded`, before work
  starts (D-113).
- `WorkRejected` waits `DisputeWindowAfterRejection`: if nobody disputes, P17 refunds the customer in full and P22 closes the
  task; the contract stays `WorkRejected` (terminal in practice). A dispute stops auto-approve and the P17 refund.
- Every ending drives the money: approved → release and payout; customer cancel → refund minus fee; withdrawal, no-show,
  rejection, suspension → full refund; ruling → release, refund or split.
- Terminal: `HireCancelled`, `WorkApproved`, `CancelledByCustomer`, `CancelledByContractor`, `ContractorNoShow`,
  `DisputeResolved`, `CancelledForSuspension` (and `WorkRejected` once its window has passed).

---

## EscrowPayment

`EscrowPaymentStatus` (`Finance/EscrowPayment.cs`). The single source of truth for money (D-089).

```mermaid
stateDiagram-v2
    [*] --> Authorizing : AuthorizePaymentMethod (Customer)
    Authorizing --> Authorized : gateway approved
    Authorizing --> AuthorizationFailed : declined, or an unconfirmed hold found later
    AuthorizationFailed --> Authorizing : new attempt (previous hold voided first)
    Authorized --> Capturing : CaptureEscrowFunds (P11)
    Capturing --> Funded : captured
    Capturing --> FundingFailed : declined
    Capturing --> AwaitingConfirmation : no answer after PaymentMaxRetries (same key)
    AwaitingConfirmation --> Funded : ConfirmEscrowCapture, money taken
    AwaitingConfirmation --> FundingFailed : ConfirmEscrowCapture, not taken
    AwaitingConfirmation --> Refunding : money taken but hire cancelled
    FundingFailed --> Authorizing : new attempt (previous hold voided first)

    Authorized --> Voiding : VoidAuthorization (hire cancelled)
    AuthorizationFailed --> Voiding : VoidAuthorization (hold exists)
    FundingFailed --> Voiding : VoidAuthorization (hold exists)
    Voiding --> Voided : void succeeded
    Voiding --> VoidFailed : declined or no answer
    VoidFailed --> Voiding : Admin records result

    Funded --> Released : ReleaseEscrowFunds (P19)
    Funded --> Frozen : FreezeEscrow (P18)
    Funded --> Refunding : RefundEscrowInFull or RefundEscrowMinusCancellationFee
    Frozen --> Released : ruling for the contractor
    Frozen --> Refunding : ruling for the customer, or SplitEscrowFunds (P21)

    Refunding --> Refunded : full refund done
    Refunding --> PartiallyRefunded : refund minus cancellation fee done
    Refunding --> Split : customer part of a split refunded
    Refunding --> RefundFailed : declined or no answer
    RefundFailed --> Refunding : Admin records result

    Released --> [*]
    Refunded --> [*]
    PartiallyRefunded --> [*]
    Split --> [*]
    Voided --> [*]
```

- Every gateway call has an idempotency key per attempt; an unanswered call is retried with the **same** key, and only an
  Admin's "did not happen" gives a new key (D-073, D-112). An unconfirmed authorization or capture is checked hourly with
  the gateway; after `PaymentConfirmationMaxDuration` it is flagged `NeedsAdmin`.
- Frozen money moves only by a dispute ruling (§9). A fee that is the whole amount, or a split whose customer part is 0, needs
  no gateway call: the escrow goes straight to `PartiallyRefunded` / `Split`. The parts always add up to the amount.
- `VoidFailed` and `RefundFailed` wait for an Admin, who records "it succeeded" (the operation completes) or "it did not
  happen" (a new attempt with a new key). Terminal: `Released`, `Refunded`, `PartiallyRefunded`, `Split`, `Voided`.

---

## Payout

`PayoutStatus` (`Finance/Payout.cs`).

```mermaid
stateDiagram-v2
    [*] --> Paying : PayoutContractor (P20), platform fee and open fines deducted
    Paying --> Paying : no answer, retry with the same key
    Paying --> PaidOut : gateway paid (or nothing left after fines)
    Paying --> Declined : declined, retries left
    Declined --> Paying : next attempt (new key)
    Paying --> Failed : declined or no answer after PayoutMaxRetries
    Failed --> PaidOut : Admin, it was paid
    Failed --> Paying : Admin, it did not happen (new key)

    PaidOut --> [*]
```

- P20 creates one payout per escrow (unique) after `EscrowReleased`, `EscrowPartiallyRefunded` (the cancellation fee) or
  `EscrowSplit` (the contractor part). The fee is `PlatformFeePercent`; open fines are taken under a per-contractor lock
  before the first call (D-124).
- `Failed` sets `NeedsAdmin` and is listed in the Admin payment tools. Terminal: `PaidOut`.

---

## DisputeTicket

`DisputeStatus` (`Execution/DisputeTicket.cs`).

```mermaid
stateDiagram-v2
    [*] --> Open : RaiseDispute (Customer or Contractor)
    Open --> Open : AddDisputeEvidence
    Open --> ResolvedForContractor : ResolveDispute (Admin)
    Open --> ResolvedForCustomer : ResolveDispute (Admin)
    Open --> ResolvedWithSplit : ResolveDispute (Admin, contractor percent)

    ResolvedForContractor --> [*]
    ResolvedForCustomer --> [*]
    ResolvedWithSplit --> [*]
```

- One dispute per contract, raised after `CompleteWork` or inside the window after `RejectWork` (D-121). Both sides add
  text and links as evidence while it is open.
- The ruling needs a note; a split needs a contractor percent. For the contractor → release (P19); for the customer → full
  refund and a penalty (P14); split → P21. Terminal: all three `Resolved…` states.

---

## ContractorFine

`ContractorFineStatus` (`Finance/ContractorFine.cs`).

```mermaid
stateDiagram-v2
    [*] --> Open : OpenContractorFine (on ContractorFined)
    Open --> Open : part collected from a payout
    Open --> Paid : fully collected

    Paid --> [*]
```

- Opened for penalties 2 to 5 of the ladder (`ContractorFineAmount`), one per contract. It is never paid directly: each
  payout of the contractor takes what it can before the gateway call, and never below 0 (D-124). Terminal: `Paid`.
