# ADR-002: Inter-Module Communication and Event-Driven Evolution via RabbitMQ

- **Status:** Accepted
- **Date:** 2026-12-18
- **Decision owners:** Person 4 — Quality, Events & DevOps Lead

## Context

In PayLink's initial modular monolith, `PaymentProcessing` must notify customers on payment completion, payment failure, and refund completion (FR-22, FR-23), and `Reconciliation` must process daily biller settlement files (FR-26) without blocking live payment traffic.

Hard Case #5 requires that an SMS provider outage (including 3 retry attempts) must **never** fail, delay, or roll back a completed payment. Similarly, nightly reconciliation batches can be CPU- and I/O-heavy and should not compete with live payment API threads.

## Decision

Adopt a **two-stage communication strategy** behind a single shared abstraction (`IPaymentEventPublisher` and `ISettlementBatchEventPublisher`):

1. **Stage 1 — Modular Monolith (In-Process Observer Pattern):**
   - `PaymentProcessing` publishes `PaymentCompletedEvent`, `PaymentFailedEvent`, and `RefundCompletedEvent` through `IPaymentEventPublisher`.
   - `InProcessPaymentEventPublisher` iterates over `IEnumerable<IPaymentEventObserver>` (such as `NotificationPaymentEventObserver`) with per-observer exception isolation. This keeps local integration tests fast and self-contained.
2. **Stage 2 — Event-Driven Evolution (RabbitMQ + Extracted Workers):**
   - When `RabbitMq:UseRabbitMq = true` (enabled in `compose.yaml`), `PayLinkApi` swaps the DI registration to `RabbitMqEventPublisher`, which publishes durable JSON messages to the `paylink.events` topic exchange (`payment.completed`, `payment.failed`, `refund.completed`, `settlement.uploaded`).
   - Two independent .NET 9 worker containers consume these durable queues:
     - `PayLink.Notifications.Worker` (`notifications.payment-events`) handles templated SMS/Push delivery and 3x retries.
     - `PayLink.Reconciliation.Worker` (`reconciliation.settlement-batches`) processes queued settlement files asynchronously.

Because `PaymentProcessing` only depends on `IPaymentEventPublisher`, evolving from in-process observers to RabbitMQ required **zero changes** to `PaymentProcessing`, `AccountsWallet`, `FeesCommissions`, `FraudChecks`, or `BillerIntegration`.

## Alternatives Considered

### Option A: Synchronous HTTP calls between modules/services
- **Pros:** Simple request/response debugging, no extra broker container.
- **Cons:** Tight temporal coupling — if the Notifications service is slow or down (e.g., retrying a failing SMS provider 3 times), the live payment HTTP request stalls or times out, violating Hard Case #5 and `NFR-02` (100 payments/sec).
- **Verdict:** Rejected for Notifications and Reconciliation.

### Option B: In-process Observer / Background Channel only (no broker)
- **Pros:** Lowest operational complexity; zero network hops.
- **Cons:** Events held in memory are lost if the API container restarts during an SMS outage or reconciliation batch; Notifications and Reconciliation cannot be scaled independently of the API.
- **Verdict:** Used only as Stage 1 (and for fast isolated unit/integration tests); superseded by RabbitMQ in Stage 2.

### Option C: RabbitMQ Topic Exchange with Durable Queues (Chosen)
- **Pros:** Durable message persistence across container restarts, clean pub/sub fan-out for future consumers (analytics, fraud alerts), independent scaling of `notifications-worker` and `reconciliation-worker`, and built-in management UI (`:15672`).
- **Cons:** Adds one infrastructure container (`rabbitmq:3-management`), requires eventual-consistency thinking, and requires idempotent consumers (deduplication by `PaymentId` + `Channel`).
- **Verdict:** Accepted.

## Consequences

- **Positive:** Payment API latency is decoupled from SMS/Push provider retries and nightly CSV reconciliation.
- **Positive:** Worker containers can be scaled horizontally or restarted without losing queued payment events.
- **Trade-off:** Operational monitoring must now include RabbitMQ readiness (`/health/ready` checks both MySQL and RabbitMQ) and consumer deduplication.
