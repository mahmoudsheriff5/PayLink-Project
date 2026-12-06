# PayLink — Phase 2 Execution Plan & 4-Person Work Distribution (.NET 9 & MySQL 8)

> **Target Deadline:** Friday, 18 December (Repository tagged `final` + PDF Report uploaded)  
> **Midterm Buffer:** Saturday, 12 December (Plan front-loads foundation before midterm and integration/evolution after)  
> **Individual Discussion:** Starting Saturday, 19 December (20 min live change + test, 10 min Q&A)  
> **Stack (Fixed from Phase 1):** `.NET 9.0` (`net9.0`), `ASP.NET Core Web API`, `EF Core 9` + `MySQL 8.0`, `xUnit` + `Coverlet`, `Docker Compose`, `GitHub Actions`, `RabbitMQ` (Phase 2 architecture evolution)

---

## 1. Alignment with Phase 1 Deliverables

Everything in this plan builds directly on what was already delivered in Phase 1:
- **Requirements ([docs/Requirements.md](../docs/Requirements.md)):** All 28 user stories (`US-01`–`US-28`), 6 NFRs (`NFR-01`–`NFR-06`), and 4 resolved ambiguities (separate `RefundRequest` workflow for `US-27`, `decimal` HALF_UP rounding to 2 decimals, rolling 60s velocity window on initiated attempts, non-mutating reconciliation flags for `Failed` payments).
- **Design Diagrams ([docs/design/](../docs/design/)):**
  - `ERD.plantuml` (21 tables — exceeds the 10-table minimum)
  - `Domain_Class_Diagram.plantuml` (exact entity names, enums, and methods)
  - `State_Diagram.plantuml` (8 states, 3 final states: `Completed`, `Rejected`, `Refunded`)
  - `Sequence_Diagram_PayLink_Pay_a_Bill_Sequence_Diagram.plantuml` & `Sequence_Diagram2_Refund_a_failed_payment.plantuml`
- **DevOps Skeleton:** `backend/PayLink.sln`, `backend/PayLinkApi` (`net9.0`, OpenAPI), `backend/PayLinkApi.Tests` (`xUnit` + `coverlet.collector`), `backend/Dockerfile`, `compose.yaml` (`mysql:8.0` + `api`), and `.github/workflows/ci.yml` (`build`, `dotnet format`, `dotnet test` with coverage).

### Critical .NET 9 + MySQL 8 Alignment Notes
1. **ERD Type Mapping to MySQL 8:** Phase 1's `ERD.plantuml` used PostgreSQL-style `UUID` and `JSONB`. In EF Core 9 + `Pomelo.EntityFrameworkCore.MySql`:
   - `UUID` → `Guid` mapped to `CHAR(36)`
   - `JSONB` → `string` mapped to MySQL `JSON` column
   - `TIMESTAMP` → `DateTime` (UTC) mapped to `DATETIME(6)`
   - `DECIMAL(14,2)` → C# `decimal` (**never** `double` or `float`, per Section 2.6) with `MidpointRounding.AwayFromZero`
2. **Prompt Log Filename Check:** The brief specifies `/docs/prompt-log.md`, whereas Phase 1 has `docs/prompt_log.md`. Rename/standardize to `docs/prompt-log.md` (or keep both in sync) so grading scripts/TAs find it immediately.
3. **Role Rotation Rule (Brief Section 7):** Roles **must rotate** between Phase 1 and Phase 2 (Requirements & Product Lead, Architecture Lead, Quality & DevOps Lead, Integration Lead). Assign the 4 team members from Phase 1 (`Youssef Ramy`, `Hana Maged`, `Abdullah Mohamed`, `Mahmoud Sherif`) to **Person 1–4** below so nobody repeats their Phase 1 lead role, and document the Phase 1 vs. Phase 2 role table in the Final Report.

---

## 2. Target Solution & Repository Architecture

To let all 4 teammates code in parallel with minimal Git merge conflicts, structure `./backend` as a **Modular Monolith** first, then evolve Notifications and Reconciliation into **RabbitMQ-backed Worker Services**:

```text
PayLink-Project/
├── .github/workflows/ci.yml              # CI (build, format, tests, >70% coverage, images) + local CD on main
├── compose.yaml                          # mysql, rabbitmq, api, notifications-worker, reconciliation-worker, 3 mock billers
├── docs/
│   ├── Requirements.md                   # (Phase 1)
│   ├── design/                           # (Phase 1 PlantUML files)
│   ├── adr/                              # (Phase 2) ADR-001, ADR-002, ADR-003
│   ├── prompt-log.md                     # (Phase 1 + >=5 new Phase 2 entries with >=5 rejected/fixed)
│   └── deployment-comparison.md          # (Phase 2) 1-page Local vs Cloud VM vs Managed Container comparison
├── scripts/
│   ├── deploy-local.ps1 / .sh            # Local deploy + /health verification
│   ├── rollback-local.ps1 / .sh          # Rollback to previous image tag
│   └── load-test.js                      # k6 (or NBomber) 100 req/s for 60s test
└── backend/
    ├── PayLink.sln
    ├── PayLink.Shared/                   # Shared contracts: DTOs, Domain Events, IAuditLogService, Cross-module interfaces
    ├── PayLinkApi/                       # Main ASP.NET Core 9 Modular Monolith API
    │   ├── Modules/
    │   │   ├── AccountsWallet/           # [Person 1] Users, Auth, Wallets, TopUps, Ledger
    │   │   ├── FraudChecks/              # [Person 1] Chain of Responsibility rules + limit configs
    │   │   ├── PaymentProcessing/        # [Person 2] State Pattern, Orchestrator, Idempotency, Refunds, Stats
    │   │   ├── FeesCommissions/          # [Person 2] Strategy Pattern, FeeRules, Promotions, Agent Commission
    │   │   ├── BillerCatalog/            # [Person 3] Billers, Services, Dynamic Fields
    │   │   ├── BillerIntegration/        # [Person 3] Adapter + Factory, Command (Retries), Callbacks, ElectroCo v2
    │   │   ├── Notifications/            # [Person 4] In-process Observer -> RabbitMQ Publisher + Notification API
    │   │   └── Reconciliation/           # [Person 4] Settlement upload/report API + Reconciliation engine
    │   ├── Infrastructure/               # PayLinkDbContext, EF Core Migrations, Seeders, RabbitMQ Publisher
    │   └── Program.cs
    ├── PayLink.Notifications.Worker/     # [Person 4] Extracted Event-Driven Worker (Dockerfile + RabbitMQ consumer)
    ├── PayLink.Reconciliation.Worker/    # [Person 4] Extracted Event-Driven Worker (Dockerfile + RabbitMQ consumer)
    ├── MockBillers/                      # [Person 3] Mock servers (ElectroCo v1->v2, AquaCo XML, TopUpNet Async) + Dockerfile
    └── PayLinkApi.Tests/                 # xUnit Unit Tests + Integration Tests + 8 Hard Case Tests
```

### Shared Cross-Module Contracts (Define Together on Day 1)
Before branching out, agree on these 6 interfaces in `PayLink.Shared` so everyone can mock each other's modules immediately:
1. `IWalletService` *(Person 1)*: `HoldFundsAsync(walletId, amount, paymentId, idempotencyKey)`, `ReleaseHoldAsync(...)`, `SettleHoldAsync(...)`, `CreditFeeIncomeAsync(...)`, `CreditAgentCommissionAsync(...)`, `GetBalanceAsync(walletId)`.
2. `IFraudCheckService` *(Person 1)*: `EvaluateAsync(customerId, totalAmount)` → `FraudCheckResult(bool Passed, string? Reason)`.
3. `IAuditLogService` *(Person 1)*: `LogAsync(actorUserId, actorType, action, entityType, entityId, reason, metadata)` (participates in the caller's DB transaction).
4. `IFeeCalculatorService` *(Person 2)*: `CalculateAsync(serviceId, billAmount, DateTime utcNow)` → `FeeResult(decimal Fee, decimal Total, bool PromoApplied)`.
5. `IBillerAdapterFactory` & `IBillerAdapter` *(Person 3)*: `InquireAsync(request)`, `PayAsync(request)`, `QueryStatusAsync(referenceCode)`.
6. `IPaymentEventPublisher` *(Person 4)*: `PublishPaymentCompletedAsync(evt)`, `PublishPaymentFailedAsync(evt)`, `PublishRefundCompletedAsync(evt)`.

---

## 3. Equal 4-Person Responsibility Matrix

| Area | Person 1 *(Domain & Data Lead)* | Person 2 *(Architecture & Core Flow Lead)* | Person 3 *(Integration & Extensibility Lead)* | Person 4 *(Quality, Events & DevOps Lead)* |
| :--- | :--- | :--- | :--- | :--- |
| **Modules (2 each)** | Accounts & Wallet + Fraud Checks | Payment Processing + Fees & Commissions | Biller Catalog + Biller Integration (+ Mock Billers) | Notifications + Reconciliation |
| **DB Tables (21 total)** | `users`, `customers`, `agents`, `admins`, `support_employees`, `system_limit_configs`, `wallets`, `wallet_top_ups`, `ledger_entries`, `audit_logs` | `payments`, `payment_input_values`, `payment_status_history`, `fee_rules`, `promotions`, `refund_requests` | `billers`, `biller_services`, `biller_service_fields` | `notifications`, `refund_notifications`, `settlement_batches`, `settlement_records` |
| **REST Endpoints (25 total)** | 7 endpoints | 7 endpoints | 6 endpoints | 5 endpoints |
| **Design Patterns (6 total)** | **Chain of Responsibility** (Fraud Checks) | **State** (Payment Lifecycle) + **Strategy** (Fees) | **Adapter + Factory** (Billers) + **Command** (Retries) | **Observer / Pub-Sub** (Events → RabbitMQ) |
| **TDD Feature (Red→Green→Refactor)** | Atomic Ledger Hold & Fraud Chain | Payment State Machine & Fee Strategies | Biller Adapters & ElectroCo v2 | Notification Retry & Reconciliation Matcher |
| **Hard Cases (8 total)** | **#4** (Concurrency / No negative balance) | **#1** (Idempotency) & **#3** (AquaCo fail → refund) | **#2** (12s timeout → Unknown), **#6** (Dup callback), **#8** (Add new biller) | **#5** (SMS down → 3x retry → Undelivered), **#7** (Settlement mismatch on Failed) |
| **Special Phase 2 Deliverable** | EF Core + MySQL Setup, Concurrency Locking, `ADR-003` | `ADR-001`, 1-page Quality Analysis | **ElectroCo v2 Change Request** (5 pts) + 3 Mock Billers | **RabbitMQ Event-Driven Evolution**, CI/CD + Local Deploy + Rollback, Load Test (100 req/s), `ADR-002`, Deployment Comparison |
| **Prompt Log & Report** | ≥2 new entries (≥1 fixed/rejected) + Data/Security report section | ≥2 new entries (≥1 fixed/rejected) + Architecture/Patterns report section | ≥2 new entries (≥1 fixed/rejected) + ElectroCo v2 & Extensibility section | ≥2 new entries (≥1 fixed/rejected) + CI/CD, Coverage, Load Test, Final Report PDF + Demo Video assembly |

---

## 4. Detailed Plan Per Person

---

### Person 1: Accounts, Wallet, Ledger, Audit Log & Fraud Checks
**Focus:** Financial correctness (`NFR-01`), auditability (`NFR-05`), MySQL persistence foundation, and fraud protection.

#### 1. Database & Infrastructure Foundation
- Configure `Pomelo.EntityFrameworkCore.MySql` in `PayLinkApi` and create `PayLinkDbContext` with global conventions (`decimal(14,2)`, `CHAR(36)` GUIDs, UTC timestamps).
- Define EF Core entity configurations and initial migration for: `users`, `customers`, `agents`, `admins`, `support_employees`, `system_limit_configs`, `wallets`, `wallet_top_ups`, `ledger_entries`, `audit_logs`.
- Create a startup database seeder (idempotent) that populates:
  - `system_limit_configs` (`BASIC`: 5,000 EGP/day, `VERIFIED`: 30,000 EGP/day, min 5 EGP, max 10,000 EGP, velocity 5 in 60s → 10 min block).
  - System `PLATFORM` wallet (for service fee income).
  - Demo accounts (Customer Basic, Customer Verified, Agent, Admin, Support) for testing & demo video.

#### 2. Modules & Business Logic
- **Accounts & Auth (`US-01`, `US-02`, `US-21`):**
  - Customer registration (defaults to `BASIC` verification level, creates `CUSTOMER` wallet with `0.00` balances, rejects duplicates/missing fields).
  - JWT authentication (or lightweight role-based bearer auth) enforcing `Customer`, `Agent`, `Admin`, `Support` authorization across all controllers.
  - Upgrade customer to `VERIFIED` (raises daily limit to 30,000 EGP).
  - Support manual block & unblock of accounts (recorded in `audit_logs`).
- **Wallet & Ledger (`US-03`, `US-04`, `US-05`, `US-12`):**
  - **Strict Ledger Rule:** Never overwrite `available_balance` or `held_balance` without inserting immutable `ledger_entries` (`TOP_UP`, `HOLD`, `RELEASE_HOLD`, `CAPTURE`, `FEE_INCOME`, `AGENT_COMMISSION`, `REFUND`) in the same DB transaction, and provide a balance verification query (`SUM(amount)` per bucket).
  - **Concurrency Protection (Hard Case #4):** Wrap `HoldFundsAsync` in a MySQL transaction using row-level locking (`SELECT ... FROM wallets WHERE id = @id FOR UPDATE` via `FromSqlRaw`) so two simultaneous requests from the same wallet serialize cleanly — one succeeds, the second sees insufficient funds and returns `Rejected`, guaranteeing zero negative balances.
  - Top-up via `SIMULATED_CARD` (with simulated decline trigger for testing) or `AGENT_CASH`, idempotent via `idempotency_key`.
- **Audit Log (`US-25`, `NFR-05`):**
  - Implement `IAuditLogService` so every money movement and admin/support action writes an `audit_logs` record (`actor_user_id`, `actor_type`, `action`, `entity_type`, `entity_id`, `reason`, `metadata_json`, `occurred_at`) **atomically** in the same transaction.
- **Fraud Checks — Chain of Responsibility Pattern (`US-18`, `US-19`, `US-24`):**
  - Implement `IFraudCheckHandler` chain reading live values from `system_limit_configs` (no redeploy needed when updated):
    1. `AccountBlockCheckHandler` (checks `users.status == BLOCKED` and `customers.velocity_blocked_until > UtcNow`)
    2. `SinglePaymentLimitHandler` (checks `5 EGP <= amount <= 10,000 EGP`)
    3. `DailyLimitHandler` (sums today's qualifying payments + current amount against `BASIC` 5,000 / `VERIFIED` 30,000 EGP)
    4. `VelocityCheckHandler` (counts initiated payment attempts in the rolling 60s window; if `> 5`, sets `velocity_blocked_until = UtcNow + 10 min` and rejects)

#### 3. REST Endpoints (7)
1. `POST /api/auth/register` — Register customer (`US-01`)
2. `POST /api/auth/login` — Authenticate user & issue token
3. `PATCH /api/customers/{id}/verify` — Upgrade customer to `VERIFIED` (`US-02`)
4. `GET /api/wallets/{customerId}` & `GET /api/wallets/{customerId}/transactions` — View balances & ledger history (`US-03`)
5. `POST /api/wallets/{customerId}/top-ups` — Simulated card / agent cash top-up (`US-04`)
6. `PATCH /api/support/customers/{id}/block` & `PATCH /api/support/customers/{id}/unblock` — Support account blocking (`US-21`)
7. `PUT /api/admin/configs/limits` — Update daily/single/velocity limits live (`US-24`)

#### 4. Tests, TDD & Documentation
- **TDD Feature:** Commit 1 (failing tests for `VelocityCheckHandler` + `DailyLimitHandler` + atomic wallet hold), Commit 2 (implementation), Commit 3 (refactor into Chain of Responsibility).
- **Hard Case #4 Automated Test:** Spawn 2 concurrent `Task`s attempting to pay 300 EGP each from a wallet with 400 EGP → assert 1 succeeds, 1 `Rejected`, final `available_balance >= 0`.
- **Pattern Note:** Chain of Responsibility (problem, before-code if-else pyramid, AI prompt & answer, critique, final code).
- **ADR:** Write `docs/adr/ADR-003-data-ownership-and-consistency.md` (Shared MySQL with logical module ownership + row locking vs. DB-per-service).

---

### Person 2: Payment Processing, Lifecycle State Machine, Fees & Commissions
**Focus:** Core payment orchestration (Section 2.2), State & Strategy patterns, idempotency, agent commissions, and support/admin reporting.

#### 1. Modules & Business Logic
- **Fees & Commissions — Strategy Pattern (`US-16`, `US-17`, `US-24`):**
  - Implement `IFeeCalculationStrategy` + resolver:
    - `FixedFeeStrategy` (Electricity & Water: `2.50 EGP`)
    - `PercentageFeeStrategy` (Mobile top-up: `1.5%`, minimum `1.00 EGP`, `Math.Round(..., 2, MidpointRounding.AwayFromZero)`)
    - `TieredFeeStrategy` (Internet: `2.00 EGP` if `<= 200`, `4.00 EGP` if `> 200`)
    - **Promotion Override:** Check active `promotions` for the biller (`starts_at <= now <= ends_at && is_active`); if active, fee = `0.00 EGP`.
  - **Agent Commission:** `40%` of `fee_amount` (from `agents.commission_rate`), credited to the agent's `AGENT_COMMISSION` wallet **only when** payment reaches `Completed`, guarded against duplicate crediting.
- **Payment Lifecycle — State Pattern (`US-11`, Section 2.5):**
  - Implement `IPaymentState` with concrete state classes (`InitiatedState`, `FundsHeldState`, `SentToBillerState`, `UnknownState`, `FailedState`, `CompletedState`, `RejectedState`, `RefundedState`).
  - Strictly enforce allowed transitions from `State_Diagram.plantuml`; throw `InvalidPaymentTransitionException` on any illegal transition (especially from final states `Completed`, `Rejected`, `Refunded`, or auto-refunding `Unknown`).
  - Record every state transition in `payment_status_history` (`from_status`, `to_status`, `reason`, `changed_by_user_id`, `changed_at`).
- **Payment Processing Orchestrator (`US-08`, `US-09`, `US-10`, `US-12`, `US-20`, `US-27`, `US-28`):**
  - **Bill Inquiry (`US-08`):** Validate biller/service via Catalog → call `IBillerAdapter.InquireAsync` → calculate fee via Strategy → return `{ billAmount, feeAmount, totalAmount, promoApplied }`.
  - **Pay a Bill (`US-09`, `US-10`):**
    1. Check `idempotency_key` + SHA-256 `request_payload_hash`:
       - Same key + same hash → return original payment result without charging again (**Hard Case #1**).
       - Same key + different hash → return `409 Conflict`.
    2. Create `Payment` (`Initiated`) + store dynamic `payment_input_values` + audit log.
    3. Validate biller/service & calculate fee/total.
    4. Run `IFraudCheckService` → if fail, transition to `Rejected`.
    5. Call `IWalletService.HoldFundsAsync` → if insufficient, transition to `Rejected`; else transition to `FundsHeld`.
    6. Transition to `SentToBiller` → call `IBillerAdapter.PayAsync`:
       - **Success:** transition `Completed` → `SettleHoldAsync` → `CreditFeeIncomeAsync` → if agent, `CreditAgentCommissionAsync` → publish `PaymentCompleted` event.
       - **Refused (Hard Case #3):** transition `Failed` → `ReleaseHoldAsync` → transition `Refunded` → publish `PaymentFailed` event.
       - **Async Accepted (TopUpNet):** remain `SentToBiller`, keep funds held, return `202 Accepted` ("Processing").
       - **Timeout > 10s (Hard Case #2):** transition `Unknown`, keep funds held, set `next_retry_at = UtcNow + 1 min`, return `202 Accepted` ("Processing").
  - **Callback & Retry Completion Hooks:** Expose `CompletePaymentAsync(referenceCode)` and `FailAndRefundPaymentAsync(referenceCode, reason)` so Person 3's callback endpoint and retry worker reuse the exact same state-safe, idempotent settlement/refund logic.
  - **Completed-Payment Refund Requests (`US-27`):** Separate `RefundRequest` workflow (`PENDING_APPROVAL` → `APPROVED`/`REJECTED` → `COMPLETED`) that credits wallet via ledger without mutating `Completed` payment state.
  - **Support Search & Admin Daily Stats (`US-20`, `US-28`):** Search by `reference_code` with full chronological `payment_status_history`; daily totals grouped by biller (payments, fees, commissions, failures).

#### 2. REST Endpoints (7)
1. `POST /api/payments/inquiry` — Run bill inquiry + fee preview (`US-08`)
2. `POST /api/payments` — Execute payment with `Idempotency-Key` header (`US-09`, `US-10`, `US-17`)
3. `GET /api/payments/{referenceCode}` — Support/customer payment details + full status history (`US-20`)
4. `POST /api/payments/{referenceCode}/refund-requests` — Customer requests refund of completed payment (`US-27`)
5. `PATCH /api/support/refund-requests/{id}` — Support approves/rejects refund request (`US-27`)
6. `PUT /api/admin/fee-rules/{serviceId}` & `POST /api/admin/promotions` — Configure fees & promotions without redeploy (`US-16`, `US-24`)
7. `GET /api/admin/stats/daily?date=YYYY-MM-DD` — Admin daily totals report (`US-28`)

#### 3. Tests, TDD & Documentation
- **TDD Feature:** Commit 1 (failing unit tests for all 8 Payment State transitions & illegal transitions + Fee Strategies with promotions), Commit 2 (implementation), Commit 3 (refactor into State + Strategy patterns).
- **Hard Case #1 Automated Test:** Send identical payment request twice with same `Idempotency-Key` → assert 1 payment row, 1 wallet deduction, identical response; send same key with different amount → assert `409 Conflict`.
- **Hard Case #3 Automated Test:** Mock/call AquaCo returning refusal error → assert `SentToBiller` → `Failed` → `Refunded`, held balance = `0`, available balance restored, `PaymentFailed` event published.
- **Pattern Notes:** State Pattern + Strategy Pattern (before/after, AI prompt & answer, critique, repo folder mapping).
- **ADR & Quality Analysis:** Write `docs/adr/ADR-001-architecture-style.md` (Modular Monolith → Event-Driven vs. Big-Bang Microservices) + 1-page Quality Analysis (Performance, Availability, Modifiability).

---

### Person 3: Biller Catalog, Biller Integrations, Mock Billers, Retries & ElectroCo v2
**Focus:** Protocol abstraction (`Adapter + Factory`), `Command` retry scheduler, resilience (`NFR-03`), modifiability (`NFR-04`), and the **ElectroCo v2 Change Request (5 pts)**.

#### 1. Modules & Business Logic
- **Biller Catalog (`US-06`, `US-07`):**
  - EF Core entities & migrations for `billers`, `biller_services`, `biller_service_fields`.
  - Admin CRUD to add, edit, and disable billers/services (audited via `IAuditLogService`).
  - Customer endpoints returning only active billers, active services, and their required input fields (`meter_number`, `phone_number`, regex validation, min/max amounts).
  - Seed initial catalog for **ElectroCo** (Electricity), **AquaCo** (Water), and **TopUpNet** (Mobile Top-Up).
- **3 Mock Biller Servers (`backend/MockBillers/`, runnable in `compose.yaml`):**
  - Build a lightweight .NET 9 Minimal API project (or 3 small services in one Dockerfile with different ports/routes) with **fault-injection endpoints/headers** (e.g., `X-Mock-Delay-Ms: 12000`, `X-Mock-Fail: true`):
    1. **ElectroCo (v1 initially):** Fast REST JSON (`<1s`), inquiry by `meterNumber`, immediate confirmation, status query endpoint.
    2. **AquaCo:** SOAP-style XML over HTTP, slower (`2–4s`, configurable fast mode for load test), different field names & error codes, rejects payments above bill amount.
    3. **TopUpNet:** Async REST JSON, replies `202 Accepted` immediately, then sends an HTTP `POST` callback to PayLink's `/api/callbacks/topupnet` with `"success"` or `"failed"` (plus a trigger to send duplicate callbacks for Hard Case #6).
- **Biller Integration — Adapter + Factory Patterns (`US-14`, `US-15`, `NFR-03`, `NFR-04`):**
  - `IBillerAdapter` interface: `BillerCode`, `InquireAsync`, `PayAsync`, `QueryStatusAsync`.
  - `ElectroCoAdapter` (REST JSON), `AquaCoAdapter` (XML serialization/deserialization + error code mapping), `TopUpNetAdapter` (async submit + HMAC/shared-secret callback validator).
  - `BillerAdapterFactory` resolving adapters dynamically via DI (`IEnumerable<IBillerAdapter>`) keyed by `biller.code` — adding a new biller requires **only** a new adapter class + configuration/DB row.
  - **Resilience (`NFR-03`):** Dedicated named `HttpClient` per biller with a configurable **10-second timeout** (`billers.timeout_seconds`) and exception isolation so an ElectroCo outage never blocks AquaCo or TopUpNet.
- **Retry Scheduler — Command Pattern (`US-13`):**
  - `QueryPaymentStatusCommand` encapsulating a status re-query for an `Unknown` payment.
  - `UnknownPaymentRetryWorker` (`BackgroundService`) polling `payments` where `status == UNKNOWN && retry_count < 3 && next_retry_at <= UtcNow`, executing `QueryPaymentStatusCommand` on schedule **1, 5, and 15 minutes** (driven by config so tests can use 1s/2s/3s). After 3 failed/unknown attempts, leaves payment `Unknown` for nightly reconciliation (never auto-refunds!).
- **TopUpNet Callback Handler (`US-14`):**
  - Validates signature & payment reference; rejects invalid callbacks (logged to `audit_logs`); guards duplicate callbacks for already-finalized payments (ignores + logs, **Hard Case #6**).
- **Phase 2 Change Request — ElectroCo API v2 (5 Points):**
  - Apply in a **dedicated PR / commit** after v1 is verified and tagged/tested:
    - Update `mock-electroco` to v2: renamed JSON fields (e.g., `meter_id` → `subscriberMeterNo`, `amount` → `amountPiasters`), amounts converted from EGP to integer piasters (`amount * 100`), and mandatory `X-ElectroCo-Signature` (HMAC-SHA256) header.
    - Update **only** `ElectroCoAdapter.cs` (+ its config & unit tests).
    - Capture `git diff --stat` showing **zero changes** to `PaymentProcessing`, `AccountsWallet`, `FeesCommissions`, `FraudChecks`, `Notifications`, or `Reconciliation`.

#### 2. REST Endpoints (6)
1. `GET /api/billers` — List active billers (`US-07`)
2. `GET /api/billers/{id}/services` — List active services & required input fields (`US-07`)
3. `POST /api/admin/billers` — Add biller/service (`US-06`)
4. `PUT /api/admin/billers/{id}` — Edit biller/service (`US-06`)
5. `PATCH /api/admin/billers/{id}/disable` — Disable biller/service (`US-06`)
6. `POST /api/callbacks/topupnet` — Receive async TopUpNet callback (`US-14`)

#### 3. Tests, TDD & Documentation
- **TDD Feature:** Commit 1 (failing tests for `ElectroCoAdapter` v2 piaster conversion + HMAC signature verification and `AquaCoAdapter` XML mapping), Commit 2 (implementation), Commit 3 (refactor).
- **Hard Case #2 Automated Test:** Configure mock ElectroCo with 12s delay (or short test timeout) → assert payment becomes `Unknown`, funds remain held, retry scheduled.
- **Hard Case #6 Automated Test:** Send identical `"success"` callback twice to `/api/callbacks/topupnet` → assert payment completes once, wallet settled once, second callback ignored & audited.
- **Hard Case #8 Automated Test:** Register a dummy 4th biller (`GasCoAdapter`) + config and verify payment succeeds with zero modifications to existing modules (also proves `NFR-03` resilience by taking ElectroCo down while AquaCo succeeds).
- **Pattern Notes:** Adapter + Factory Pattern, and Command Pattern (before/after, AI prompt & answer, critique, repo mapping).
- **Change Request Report Section:** Document ElectroCo v2 exact changed files list + `git diff --stat` proof.

---

### Person 4: Event-Driven Evolution (Notifications & Reconciliation), CI/CD, Local Deployment & Performance
**Focus:** Architecture evolution (`Observer` → `RabbitMQ` worker services), Notifications (`US-22`, `US-23`), Reconciliation (`US-26`), CI/CD + Local Deployment + Rollback, Performance Load Test (`NFR-02`), and Final Submission packaging.

#### 1. Modules & Architecture Evolution
- **Phase 2a — Modular Monolith (Observer Pattern):**
  - EF Core entities & migrations for `notifications`, `refund_notifications`, `settlement_batches`, `settlement_records`.
  - Implement in-process `IPaymentEventPublisher` with observers for `PaymentCompleted`, `PaymentFailed`, and `RefundCompleted`.
  - **Notifications (`US-22`, `US-23`):** Template-based SMS & Push (and Email) mock providers with configurable failure toggle. If provider fails, retry **up to 3 times**, then mark `UNDELIVERED` with `last_error` — **never** rolling back or failing the payment (**Hard Case #5**).
  - **Reconciliation (`US-26`):** Accept a daily settlement file (CSV/JSON) from a biller, compare against PayLink `payments`, create `settlement_batches` + `settlement_records` (`MATCHED`, `MISMATCH`, `MISSING_IN_PAYLINK`, `MISSING_IN_BILLER`). If settlement lists a payment PayLink marked as `Failed`, flag `MISMATCH` with `discrepancy_notes` and **do not** auto-mutate payment status or wallet (**Hard Case #7**).
- **Phase 2b — Event-Driven Evolution via RabbitMQ:**
  - Add `rabbitmq:3-management` to `compose.yaml` with healthcheck.
  - Swap `IPaymentEventPublisher` implementation in `PayLinkApi` to publish durable events to RabbitMQ (`MassTransit` or `RabbitMQ.Client`).
  - Extract two runnable .NET 9 Worker projects with their own Dockerfiles, wired into `compose.yaml`:
    - `PayLink.Notifications.Worker`: consumes `PaymentCompleted`, `PaymentFailed`, `RefundCompleted` queues and executes delivery + 3x retry.
    - `PayLink.Reconciliation.Worker`: consumes `SettlementBatchUploaded` queue and runs reconciliation asynchronously.

#### 2. DevOps, CI/CD, Local Deployment & Performance
- **Health Checks:** Add `/health` (liveness) and `/health/ready` (checking MySQL + RabbitMQ connectivity).
- **GitHub Actions CI/CD (`.github/workflows/ci.yml`):**
  - **On every push / PR:** `dotnet restore` → `dotnet build` → `dotnet format --verify-no-changes` → `dotnet test --collect:"XPlat Code Coverage"` → **Coverage check > 70% on domain logic** (using `ReportGenerator` / Coverlet threshold) → build all Docker images (`api`, `notifications-worker`, `reconciliation-worker`, `mock-billers`).
  - **On push to `main`:** Local deployment job (using a self-hosted GitHub Actions runner on a team laptop, or documented local CD trigger script) that runs `docker compose up -d --build`, waits for `/health/ready` to return `200 OK`, and supports rollback via `scripts/rollback-local.ps1` (tagging previous working image `:previous` and reverting if health check fails).
- **Performance Load Test (`NFR-02`):**
  - Write a `k6` (or `NBomber`) script in `scripts/load-test.js` that executes **100 payments/second sustained for 60 seconds** against the mock billers (with AquaCo mock delay disabled in load-test mode) and save the summary report/screenshot for the Final Report.
- **Minimal UI / CLI Client + README:**
  - Enable interactive OpenAPI UI (**Scalar** or **Swagger UI** at `/swagger` or `/scalar/v1`) plus a tiny `PayLink.Cli` or single-page HTML test client for the demo.
  - Update `README.md` so a stranger can run the full stack in **2 commands** (`git clone <repo>` and `docker compose up --build`).

#### 3. REST Endpoints (5)
1. `GET /api/notifications/my` — View customer's notifications & delivery status (`US-22`, `US-23`)
2. `POST /api/reconciliation/batches` — Upload/submit biller settlement file (`US-26`)
3. `GET /api/reconciliation/batches/{id}/report` — View reconciliation summary & flagged discrepancies (`US-26`)
4. `GET /health` — Liveness probe
5. `GET /health/ready` — Readiness probe (MySQL + RabbitMQ)

#### 4. Tests, TDD & Documentation
- **TDD Feature:** Commit 1 (failing tests for Notification 3x retry → `UNDELIVERED` + Reconciliation `Failed` payment `MISMATCH` flagging), Commit 2 (implementation), Commit 3 (refactor).
- **Hard Case #5 Automated Test:** Force mock SMS provider to return 500 → trigger `PaymentCompleted` → assert payment stays `Completed`, SMS attempted 4 times (initial + 3 retries), final status `UNDELIVERED`.
- **Hard Case #7 Automated Test:** Seed a `Failed` payment, upload settlement file containing its reference → assert `settlement_records.reconciliation_status == MISMATCH`, payment remains `Failed`, wallet unchanged.
- **Pattern Note:** Observer / Pub-Sub Pattern (before/after, AI prompt & answer, critique, repo mapping).
- **ADR & Deployment Comparison:**
  - Write `docs/adr/ADR-002-module-communication-and-event-broker.md` (In-process events vs. RabbitMQ vs. HTTP synchronous calls).
  - Write 1-page `docs/deployment-comparison.md` comparing Local Docker Compose vs. Cloud VM (e.g., Azure VM / AWS EC2) vs. Managed Container Service (e.g., Azure Container Apps / AWS ECS Fargate) in cost, scaling, and risk.

---

## 5. Timeline & Milestones (Planned Around Dec 12 Midterm)

| Window | Milestone | Goals & Exit Criteria |
| :--- | :--- | :--- |
| **Days 1–2** *(Dec 6–7)* | **Foundation & Contracts** | Agree on `PayLink.Shared` interfaces; Person 1 pushes `PayLinkDbContext` + MySQL migrations + seeder; Person 3 spins up 3 mock billers in `compose.yaml`; everyone opens feature branches. |
| **Days 3–5** *(Dec 8–10)* | **Modular Monolith MVP** | All 4 teammates finish their core modules, 25 REST endpoints, OpenAPI docs, and TDD features (Red → Green → Refactor commits). End-to-end payment works through ElectroCo, AquaCo, TopUpNet. |
| **Days 6–7** *(Dec 11–12)* | **Midterm Buffer** | Light bug fixes & PR reviews only — focus on the **Dec 12 Midterm**. |
| **Days 8–10** *(Dec 13–15)* | **Hard Cases, Evolution & ElectroCo v2** | All 8 Hard Case automated tests pass; Person 4 extracts Notifications & Reconciliation workers via RabbitMQ; Person 3 applies **ElectroCo v2 Change Request** in an isolated PR and verifies `git diff --stat`. |
| **Days 11–12** *(Dec 16–17)* | **CI/CD, Load Test & Docs** | CI enforces >70% domain coverage; local CD deploys on `main` + `/health/ready` + rollback tested; 100 req/s load test captured; 3 ADRs, 5+ pattern notes, deployment comparison, prompt log (≥5 new entries, ≥5 fixed/rejected), and 2-command `README.md` completed. |
| **Day 13** *(Dec 18 — Due)* | **Final Report, Demo Video & Tag** | Assemble max-15-page PDF Report; record 8-minute Demo Video; clean-clone test (`docker compose up --build`); merge to `main`, verify green pipeline, create & push Git tag **`final`**, upload PDF report. |
| **Day 14+** *(Dec 19+)* | **Individual Discussion Prep** | 30-min team walkthrough so every member can explain all modules and practice a 20-min live change (e.g., adding a new biller adapter, fee strategy, or notification channel + unit test). |

---

## 6. Shared Team Standards & Submission Checklist

### Git, PR & AI Rules (Graded in Rubric)
- **Protected `main` branch:** Every feature goes through a Pull Request reviewed by at least 1 teammate.
- **TDD Commit Convention (Required for ≥3 features):** Use clear commit messages so the TA can inspect history easily:
  - `test(fees): add failing tests for tiered and promo fee calculation [RED]`
  - `feat(fees): implement tiered and promo fee calculation [GREEN]`
  - `refactor(fees): extract IFeeCalculationStrategy implementations [REFACTOR]`
- **AI Attribution:** Name the AI tool in the commit message whenever AI wrote more than half of a change (e.g., `Co-authored/assisted by Gemini`).
- **Prompt Log (`docs/prompt-log.md`):** Each person adds **at least 2 Phase 2 entries** (8 total), ensuring **at least 5 entries overall** document an AI suggestion you **rejected or fixed** with a clear technical reason.

### Final Report Budget (Max 15 Pages)
- **Pages 1–2:** Team Roles (Phase 1 vs. Phase 2 rotation) + Architecture Overview & Event-Driven Evolution *(Person 2 + Person 4)*
- **Pages 3–4:** ADRs Summary (`ADR-001`, `ADR-002`, `ADR-003`) + 1-Page Quality Analysis *(Person 1 + Person 2 + Person 4)*
- **Pages 5–9:** 5+ Design Patterns Catalogue (Problem, Before, AI Prompt/Answer, Critique, Final Code, Folder Mapping Table) *(1 page per pattern, owned by each pattern's author)*
- **Page 10:** ElectroCo v2 Change Request Proof (`git diff --stat` + changed files list) *(Person 3)*
- **Pages 11–12:** TDD Evidence, Coverage Report (>70% domain), 8 Hard Cases Table, 100 req/s Load Test Results *(Person 4 + All)*
- **Pages 13–14:** CI/CD Pipeline, Local Deployment, Health Check, Rollback + 1-Page Deployment Comparison *(Person 4)*
- **Page 15:** AI Lessons Learned (metrics from `docs/prompt-log.md`: accepted vs. fixed vs. rejected) *(All)*

### 8-Minute Demo Video Script
- **0:00–1:30** *(Person 1):* Register/top-up wallet, show ledger entries & fraud limit check.
- **1:30–3:30** *(Person 2 + Person 3):* Bill inquiry + Pay a bill through ElectroCo v2 (showing fee & piaster/signature logs) + TopUpNet async callback.
- **3:30–5:30** *(Person 2 + Person 3):* Failed payment via AquaCo XML → show `Failed` → hold released → `Refunded` + customer failure notification.
- **5:30–8:00** *(Person 4):* Show RabbitMQ worker consuming events, reconciliation discrepancy report, and push to `main` triggering GitHub Actions CI + local deployment + `/health/ready` check.

### Pre-Tag (`final`) Verification Checklist
- [ ] Clean clone + 2 commands from `README.md` starts API, MySQL, RabbitMQ, Workers, and 3 Mock Billers.
- [ ] All 25 REST endpoints visible in OpenAPI (`/swagger` or `/scalar/v1`).
- [ ] All 8 Hard Case tests pass in CI.
- [ ] Domain logic line coverage > 70% reported in GitHub Actions.
- [ ] 3+ TDD features clearly visible in `git log` (Red → Green → Refactor).
- [ ] 5+ design patterns implemented & critiqued in report.
- [ ] 3 ADRs in `/docs/adr/` + Notifications & Reconciliation running via RabbitMQ in `compose.yaml`.
- [ ] ElectroCo v2 change absorbed only in `BillerIntegration` + config.
- [ ] Push to `main` builds, tests, deploys locally, passes `/health/ready`, and rollback is documented.
- [ ] `docs/prompt-log.md` has ≥5 new Phase 2 entries (≥5 rejected/fixed total).
- [ ] Final PDF Report (≤15 pages) + 8-minute Demo Video ready, and repo tagged `final`.
