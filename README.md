# TaskMarket

[![CI](https://github.com/MTM2025MT/TaskMarketV2/actions/workflows/ci.yml/badge.svg?branch=main)](https://github.com/MTM2025MT/TaskMarketV2/actions/workflows/ci.yml)
![.NET 10](https://img.shields.io/badge/.NET-10-512BD4)
![Tests](https://img.shields.io/badge/tests-605%20passing-brightgreen)

A marketplace backend for home services. A **Customer** posts a task and hires a **Contractor**, either with a **direct
offer** to one contractor or through **public bidding**; both sides can negotiate price and date. The customer's money is
held in **escrow** until the work is approved, then the platform fee is taken and the contractor is paid out. Cancellations,
no-shows, rejections and **disputes ruled by an Admin** are handled, with penalties for contractors who break the rules.

**Main flow:** task → direct offer *or* bidding → hire → escrow → work → approve → payout → reviews

ASP.NET Core Web API on .NET 10 · Clean Architecture · DDD · SQL Server · 605 automated tests ·
`docker compose up` and open Swagger.

---

## Design: event storming

The design started from an Event Storming session. These are the main events of the happy path:

```mermaid
flowchart LR
    A[AccountRegistered] --> B[ContractorActivated] --> C[TaskPublished] --> D[BidAccepted]
    D --> E[ContractorHired] --> F[EscrowFunded] --> G[WorkCompleted] --> H[WorkApproved]
    H --> I[EscrowReleased] --> J[ContractorPaidOut] --> K[ContractorReviewed]

    classDef event fill:#ffb36b,stroke:#c26a12,color:#1a1a1a
    class A,B,C,D,E,F,G,H,I,J,K event
```

The board, one image per phase (click an image to open it full size). The sticky notes are small, so the images are an
overview; the legend is [here](docs/images/event-storming-legend.png).

| Phase 0 – Identity & Access | Phase 1 – Discovery & Matching | Phase 2 – Contract, Escrow & Execution |
| :---: | :---: | :---: |
| [![Phase 0 board](docs/images/event-storming-phase0-identity.png)](docs/images/event-storming-phase0-identity.png) | [![Phase 1 board](docs/images/event-storming-phase1-discovery.png)](docs/images/event-storming-phase1-discovery.png) | [![Phase 2 board](docs/images/event-storming-phase2-execution.png)](docs/images/event-storming-phase2-execution.png) |
| Registration, email verification, contractor identity check and activation. | Task draft, direct offer with counter-offers, or public bidding with counter-bids, then hire. | Escrow payment, work, approval or revision, cancellation and no-show, rejection, dispute, payout, reviews. |

**Open the interactive board to zoom in:**
https://miro.com/app/board/uXjVENXrrO4=/?share_link_id=287050664017

The code follows the board: every command, event and aggregate name comes from it, and the policies **P1–P22** in the code
(`*Policy` classes) are the purple notes on the board. The board is the first version of the design; every later change is
recorded with its reason in [docs/DECISIONS.md](docs/DECISIONS.md).

---

## Tech stack and architecture

| | |
| --- | --- |
| **Runtime** | .NET 10, ASP.NET Core Web API, Swagger UI |
| **Data** | SQL Server, EF Core 10 (migrations, rowversion, filtered unique indexes) |
| **Application** | [Mediator](https://github.com/martinothamar/Mediator) (source-generated CQRS), FluentValidation, ErrorOr → ProblemDetails |
| **Background work** | Transactional Outbox + Hangfire (policies, timers, daily reconciliation, hourly payment confirmation) |
| **Auth** | ASP.NET Core Identity, JWT access tokens, rotating refresh tokens in an HttpOnly cookie, roles Customer / Contractor / Admin |
| **Payments** | `IPaymentGateway` with a configurable fake gateway (decline, timeout, "succeeded but the answer was lost", …) |
| **Tests** | xUnit, Shouldly, WebApplicationFactory against a real SQL Server |
| **CI** | GitHub Actions: build with warnings as errors, `dotnet format`, vulnerable-package check, tests on SQL Server 2022, gitleaks, Dependabot |

**Clean Architecture** — `Domain` (aggregates, events, rules; no dependencies) ← `Application` (commands, queries,
policies) ← `Infrastructure` (EF Core, Hangfire, gateway, email) ← `Api` (controllers).

**5 modules, DDD aggregates.** Each aggregate guards its own rules and raises domain events. Events are saved in an
**outbox** in the same transaction as the change; Hangfire delivers them to policies, which send System commands. Each
handler runs at most once per event, so a retry never acts twice.

```mermaid
flowchart LR
    subgraph Identity
        UserAccount
        ContractorProfile
    end
    subgraph Marketplace
        TaskItem
        DirectOffer
        Bid
    end
    subgraph Communication
        ChatChannel
    end
    subgraph Execution
        JobContract
        DisputeTicket
        Review
    end
    subgraph Finance
        EscrowPayment
        Payout
        CustomerWallet
        ContractorFine
    end

    Identity -- "contractor activated" --> Marketplace
    Marketplace -- "offer or bid accepted (P7)" --> Execution
    Marketplace -- "offer sent / bid submitted (P3)" --> Communication
    Execution -- "hired, approved, cancelled, ruled" --> Finance
    Execution -- "penalize (P14)" --> Identity
    Finance -- "escrow funded" --> Execution
```

**Main tables:**

```mermaid
erDiagram
    UserAccounts ||--o| ContractorProfiles : "may be a contractor"
    UserAccounts ||--o{ Tasks : "posts"
    UserAccounts ||--o| CustomerWallets : "has"
    Tasks ||--o{ DirectOffers : "receives"
    Tasks ||--o{ Bids : "receives"
    ContractorProfiles ||--o{ DirectOffers : "receives"
    ContractorProfiles ||--o{ Bids : "submits"
    Tasks ||--o{ ChatChannels : "has"
    Tasks ||--o{ JobContracts : "hired through"
    ContractorProfiles ||--o{ JobContracts : "works on"
    JobContracts ||--o| EscrowPayments : "paid by"
    EscrowPayments ||--o| Payouts : "paid out by"
    JobContracts ||--o| DisputeTickets : "disputed in"
    JobContracts ||--o{ Reviews : "reviewed in"
    ContractorProfiles ||--o{ ContractorFines : "owes"

    UserAccounts {
        guid Id PK
        string Email
        string FirstName
        string LastName
    }
    ContractorProfiles {
        guid Id PK
        guid UserAccountId FK
        string Status
        string City
        int PenaltyCount
        bool IsSuspended
    }
    Tasks {
        guid Id PK
        guid CustomerAccountId FK
        int CategoryId FK
        string Status
        datetime ScheduledDateUtc
        int BiddingRound
    }
    DirectOffers {
        guid Id PK
        guid TaskId FK
        guid ContractorProfileId FK
        string Status
        decimal Price
    }
    Bids {
        guid Id PK
        guid TaskId FK
        guid ContractorProfileId FK
        string Status
        decimal Price
    }
    JobContracts {
        guid Id PK
        guid TaskId FK
        guid ContractorProfileId FK
        string Status
        decimal Price
        datetime ScheduledDateUtc
    }
    EscrowPayments {
        guid Id PK
        guid JobContractId FK
        string Status
        decimal Amount
        decimal RefundAmount
        bool NeedsAdmin
    }
    Payouts {
        guid Id PK
        guid EscrowPaymentId FK
        string Status
        decimal PlatformFee
        decimal FineDeducted
        decimal NetAmount
    }
    DisputeTickets {
        guid Id PK
        guid JobContractId FK
        string Status
        int ContractorPercent
    }
```

Also: `ChatMessages`, `DirectOfferRounds`, `BidRounds`, `DiscountCredits`, `ContractorPenalties`, `DisputeEvidence`,
`PaymentAuditEntries` (append-only), `OutboxMessages`, `RefreshTokens` and the Identity / Hangfire tables.

### State diagrams

The two aggregates that carry the money and the work. All nine lifecycles, drawn from the code, are in
[docs/STATE-DIAGRAMS.md](docs/STATE-DIAGRAMS.md).

**JobContract**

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

**EscrowPayment**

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

---

## Interesting problems solved

- **Lost gateway responses.** Every gateway call carries an idempotency key per attempt. When the provider does not
  answer, the call is retried with the *same* key, so a lost "success" can never charge the customer twice; a test proves
  it (D-073, D-090).
- **Escrow is the single source of truth for money.** The contract only keeps a "Funded" copy that is refused unless the
  escrow matches (D-079, D-089). A daily reconciliation job reports every contract/escrow mismatch and stuck call to the
  Admins (D-087, D-127), and an hourly job asks the gateway about unconfirmed payments (D-086, D-094).
- **Stale timers.** Timers are never cancelled; instead each one re-checks the state when it fires. The auto-approve
  deadline is stored on the contract, so a timer left over from before a revision does nothing (D-041, D-096).
- **Race conditions.** Aggregates have a SQL Server `rowversion`; two users acting at once get a 409 instead of a lost
  update. Filtered unique indexes enforce "one open offer per task" and "one accepted bid per round" in the database, and
  payments and payouts take per-contract / per-contractor locks (D-043).
- **Disputes and split money that always adds up.** An Admin rules for the contractor, for the customer, or with a split.
  The contractor part is rounded once and the customer part is `amount − contractor part`, so the two always add up to
  the cent; frozen escrow moves only through a ruling (D-122).
- **Penalty ladder and fines.** A contractor at fault is warned, then fined, then suspended (`PenaltyLadder`). Fines are
  taken from the next payouts, never below 0; a suspension cancels future jobs with a full refund (D-123 – D-125).
- **Admin payment tools with an audit log.** Stuck payments and payouts are listed for an Admin, who can ask the provider
  and record the real result. Only an Admin's "it did not happen" creates a new idempotency key, and every gateway call and
  Admin action is written to an append-only audit table (D-109 – D-112).

---

## How to run

### Docker (API + SQL Server)

Requires Docker Desktop.

```bash
cp .env.example .env        # then replace the placeholder values in .env
docker compose up --build
```

- Swagger UI: **http://localhost:8080/swagger**. The database is created and migrated on startup, and the Admin account
  from `.env` is seeded. Set `DEMO_DATA_ENABLED=true` for 5 demo customers and 8 contractors.
- No SMTP server is used: verification emails are written as `.eml` files. Read them with
  `docker compose exec api ls App_Data/mail` and `docker compose cp api:/app/App_Data/mail ./mail`.
- In Swagger: `POST /api/auth/login`, copy `accessToken`, click **Authorize**, paste the token.
- `docker compose down -v` removes the containers and the database.

### Locally (SQL Server LocalDB)

Requires the .NET 10 SDK and SQL Server LocalDB. Secrets go in `dotnet user-secrets`, never in `appsettings*.json`.

```powershell
cd src/TaskMarket.Api
dotnet user-secrets set "Jwt:SigningKey" "<random string, at least 32 characters>"
dotnet user-secrets set "Seed:Admin:Email" "admin@taskmarket.local"
dotnet user-secrets set "Seed:Admin:Password" "<strong password>"
cd ../..
dotnet run --project src/TaskMarket.Api --launch-profile http
```

Swagger UI: http://localhost:5065/swagger · Hangfire dashboard: http://localhost:5065/hangfire · emails in
`src/TaskMarket.Api/App_Data/mail/`. More options (demo data, fake gateway outcomes) are in
[docs/PROGRESS.md](docs/PROGRESS.md#run-locally).

### Tests

```powershell
dotnet test                                # all tests
dotnet test tests/TaskMarket.Domain.Tests  # domain only, no database
```

| Project | Tests | What |
| --- | ---: | --- |
| `TaskMarket.Domain.Tests` | 352 | One test per row of the event model: given state → when command → then event or error |
| `TaskMarket.Api.IntegrationTests` | 253 | HTTP → database → outbox → policies, against a real SQL Server; end-to-end flow per phase |

Integration tests create and drop `TaskMarket_IntegrationTests` on LocalDB; set `TASKMARKET_TEST_CONNECTION` to use
another SQL Server (CI uses a SQL Server 2022 container).

---

## Documentation

- [docs/DECISIONS.md](docs/DECISIONS.md) — every decision not in the original design, with date and reason (D-001 … D-128).
- [docs/STATE-DIAGRAMS.md](docs/STATE-DIAGRAMS.md) — lifecycle of every aggregate, from the code.
- [docs/PHASE-3B-REVIEW.md](docs/PHASE-3B-REVIEW.md), [docs/PHASE-4-REVIEW.md](docs/PHASE-4-REVIEW.md) — phase plans,
  assumptions and the map from each board arrow to its tests.
- [docs/PROGRESS.md](docs/PROGRESS.md) — status, routes, how to run, open items.
- [docs/TaskMarket-BUILD-SPEC.md](docs/TaskMarket-BUILD-SPEC.md) — the build specification produced from the board.

---

## Planned (Phase 5)

- **Check-in code:** at the job, the customer is shown a check-in code (QR code and 6 digits) for the contract.
- **StartWork requires it:** the contractor enters or scans the customer's code; StartWork is refused without the right code.
- **"Customer not present" report with GPS:** the contractor can report that the customer is not there, with their GPS
  position, so a contractor who came but could not start is not marked as a no-show.
- Also: a real payment gateway with webhooks, a frontend, and SignalR chat.
