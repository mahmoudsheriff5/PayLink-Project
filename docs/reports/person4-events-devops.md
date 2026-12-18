# Person 4 — Event-Driven Evolution, Notifications, Reconciliation & DevOps Report

## 1. Scope & Ownership

- **Modules:** `Notifications` (`notifications`, `refund_notifications`) and `Reconciliation` (`settlement_batches`, `settlement_records`).
- **Architecture Evolution:** Extracted `PayLink.Notifications.Worker` and `PayLink.Reconciliation.Worker` behind `RabbitMQ` (`paylink.events` topic exchange) in `compose.yaml`.
- **DevOps & Quality:** Upgraded `.github/workflows/ci.yml` (MySQL 8 service, >70% domain coverage gate, 4 Docker image builds, local CD job), `scripts/deploy-local.ps1`, `scripts/rollback-local.ps1`, `scripts/load-test.js`, `/health` + `/health/ready`, `ADR-002`, and `docs/deployment-comparison.md`.

## 2. Design Pattern Catalogue Entry — Observer / Pub-Sub Pattern

- **Problem:** When a payment completes or fails, PayLink must send SMS and Push notifications with up to 3 retries (`US-22`, `US-23`). Calling notification providers directly inside `PaymentOrchestrationService` tightly couples payment settlement to external SMS/Push latency and risks rolling back or failing a completed payment when an SMS provider is down (**Hard Case #5**).
- **Code Before (Tightly Coupled):**
  ```csharp
  // Anti-pattern: PaymentProcessing directly calls SMS/Push inside PayAsync
  await _walletService.SettleHoldAsync(...);
  await _smsProvider.SendAsync(customer.Phone, "Paid"); // If SMS throws or retries 3x, payment API fails/stalls!
  ```
- **AI Refactoring Prompt & Answer:**
  - *Prompt:* "Refactor PayLink's payment completion/failure notifications using the Observer pattern behind `IPaymentEventPublisher` so payment orchestration has zero dependency on SMS/Push providers, and later swap cleanly to RabbitMQ workers."
  - *AI Answer:* Suggested introducing `IPaymentEventObserver`, `NotificationPaymentEventObserver`, and `InProcessPaymentEventPublisher`, plus a `RabbitMqEventPublisher` implementing the same `IPaymentEventPublisher` interface.
- **Critique of AI Answer (What Was Risky/Fixed):**
  - The initial AI draft invoked observers with `Task.WhenAll(...)` using a shared scoped `PayLinkDbContext` and did not catch per-observer exceptions. In EF Core, concurrent operations on a single `DbContext` instance throw `InvalidOperationException`, and an uncaught exception from a failing SMS provider would bubble back into `PaymentOrchestrationService`.
  - **Fix Applied:** Invoked observers sequentially inside per-observer `try/catch` blocks in `InProcessPaymentEventPublisher`, and isolated RabbitMQ publish errors in `RabbitMqEventPublisher` so a broker or notification outage can never abort a completed payment.
- **Repository Folder Mapping:**

| Pattern | Files / Folders |
| :--- | :--- |
| **Observer (In-Process Subject + Observer)** | `backend/PayLinkApi/Modules/Notifications/Observers/PaymentEventObservers.cs` |
| **Pub-Sub Broker Evolution (RabbitMQ)** | `backend/PayLink.Shared/Messaging/RabbitMqOptions.cs`, `backend/PayLinkApi/Infrastructure/Messaging/RabbitMqEventPublisher.cs`, `backend/PayLink.Notifications.Worker/`, `backend/PayLink.Reconciliation.Worker/` |

## 3. Hard Cases Verified

- **Hard Case #5 (`NotificationServiceTests.HardCase5_SmsProviderDown_RetriesThreeTimesMarksUndelivered_AndDoesNotAffectCompletedPayment`):** Simulates a 503 SMS outage during `PaymentCompletedEvent`; verifies payment remains `COMPLETED`, SMS executes 4 total attempts (1 initial + 3 retries) then transitions to `UNDELIVERED` with an audit log, while Push still succeeds (`SENT`).
- **Hard Case #7 (`ReconciliationServiceTests.HardCase7_SettlementListsFailedPayment_FlagsMismatchWithoutMutatingPaymentOrWallet`):** Uploads a CSV settlement file referencing a `FAILED` payment; verifies `ReconciliationStatus == "MISMATCH"` with `DiscrepancyNotes`, while the payment stays `FAILED` and wallet balances remain untouched.

## 4. CI/CD Pipeline, Health Checks & Rollback

- **CI (`.github/workflows/ci.yml`):** Spins up a `mysql:8.0` service container, runs `dotnet restore`, `dotnet build`, `dotnet format --verify-no-changes`, `dotnet test --collect:"XPlat Code Coverage"`, enforces **>= 70% domain logic line coverage**, and builds Docker images for `api`, `notifications-worker`, `reconciliation-worker`, and `mock-billers`.
- **Local Deployment & Rollback:** On push to `main`, runs `scripts/deploy-local.ps1`, which tags existing `:latest` images as `:previous`, executes `docker compose up -d --build`, polls `GET /health/ready` (verifying both MySQL and RabbitMQ), and automatically runs `scripts/rollback-local.ps1` if readiness fails.
