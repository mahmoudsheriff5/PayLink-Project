# Person 3 — Biller Catalog, Biller Integration & Mock Billers Report

## Scope and ownership

Person 3 owns the **Biller Catalog** and **Biller Integration** modules in `PayLinkApi`, plus the standalone **MockBillers** project (`backend/MockBillers/`), covering the three MySQL tables `billers`, `biller_services`, and `biller_service_fields`, and six REST endpoints:

1. `GET /api/billers` — List active billers with active services (`US-07`).
2. `GET /api/billers/{id}/services` — List active services and ordered dynamic input fields (`US-07`).
3. `POST /api/admin/billers` — Create biller, services, and fields with audit logging (`US-06`).
4. `PUT /api/admin/billers/{id}` — Update biller, services, and fields with audit logging (`US-06`).
5. `PATCH /api/admin/billers/{id}/disable` — Disable a biller or individual service with audit logging (`US-06`).
6. `POST /api/callbacks/topupnet` — Process signed asynchronous TopUpNet callbacks (`US-14`).

## Design patterns implemented

### 1. Adapter + Factory Pattern (`US-15`, `NFR-04`)

- **Problem:** Each external biller speaks a different protocol, field schema, currency unit, and error model (ElectroCo v2 REST JSON with integer piasters and HMAC-SHA256 headers, AquaCo SOAP/XML with EGP amounts, TopUpNet async REST JSON `202 Accepted` + signed webhook callbacks).
- **Implementation:**
  - `INamedBillerAdapter` extends `PayLink.Shared.Interfaces.IBillerAdapter` with `BillerCode` without modifying the shared `IBillerAdapter` contract used by existing modules and tests.
  - Concrete adapters: `ElectroCoAdapter`, `AquaCoAdapter`, `TopUpNetAdapter`.
  - `BillerAdapterFactory` implements `IBillerAdapterFactory` by indexing `IEnumerable<INamedBillerAdapter>` registered in DI by `BillerCode`.
- **Modifiability proof (Hard Case #8):** Registering a new `GasCoAdapter : INamedBillerAdapter` in DI allows `IBillerAdapterFactory.GetAdapter("GASCO")` to resolve and execute payments with zero edits to `BillerAdapterFactory`, `PaymentProcessing`, `AccountsWallet`, `FeesCommissions`, or `FraudChecks`.

### 2. Command Pattern (`US-13`)

- **Problem:** When a biller times out (> 10s), the payment moves to `UNKNOWN` with funds held and must be re-queried on a bounded schedule without duplicating settlement logic.
- **Implementation:**
  - `IUnknownPaymentStatusCommand` and `QueryPaymentStatusCommand` encapsulate a single status re-query against the biller adapter and delegate confirmed/refused outcomes to `IPaymentOrchestrationService.CompletePaymentAsync` / `FailAndRefundPaymentAsync`.
  - `UnknownPaymentRetryWorker` (`BackgroundService`) polls due `UNKNOWN` payments (`RetryCount < 3 && NextRetryAt <= UtcNow`).
  - Retry schedule defaults to `1, 5, and 15 minutes` (`RetryDelaysSeconds: [60, 300, 900]`). After 3 unresolved attempts, `NextRetryAt` is cleared and the payment remains `UNKNOWN` for reconciliation without auto-refunding.

## Resilience (`NFR-03`) and ElectroCo v2 Integration

- **Isolated Named `HttpClient`s:** `Program.cs` registers dedicated named `HttpClient` instances (`ELECTROCO`, `AQUACO`, `TOPUPNET`) with independent 10-second timeouts so an ElectroCo failure or timeout never blocks AquaCo or TopUpNet.
- **ElectroCo v2 Contract:** `ElectroCoAdapter` and `MockBillers` (`MOCK_BILLER_MODE=ELECTROCO`) were upgraded from ElectroCo v1 (`/api/v1/bills/*`, `meterNumber`, decimal `amount` in EGP, unsigned) to ElectroCo v2 (`/api/v2/bills/inquire`, `/api/v2/bills/pay`, `/api/v2/bills/status/{paymentReference}`) using `subscriberMeterNo`, integer `amountPiasters` (`MidpointRounding.AwayFromZero`), and `X-ElectroCo-Signature` (HMAC-SHA256).
- **Change Request Proof (`git show --stat 99968f4`):**

```text
 backend/MockBillers/Program.cs                     |  86 ++++++++++-------
 ...oAdapterTests.cs => ElectroCoAdapterV2Tests.cs} |  45 ++++++---
 .../BillerIntegration/MockBillersEndpointTests.cs  |  25 +++--
 .../BillerIntegration/Adapters/ElectroCoAdapter.cs | 107 +++++++++++++--------
 backend/PayLinkApi/appsettings.json                |   1 +
 compose.yaml                                       |   1 +
 6 files changed, 169 insertions(+), 96 deletions(-)
```

Zero files changed in `PaymentProcessing`, `AccountsWallet`, `FeesCommissions`, `FraudChecks`, `Notifications`, or `Reconciliation`.

## Mock Billers & Hard Case Verification

- `backend/MockBillers/` hosts all three mock biller modes (`ELECTROCO`, `AQUACO`, `TOPUPNET`, or `ALL`) via a single `.NET 9` Minimal API + `Dockerfile`, wired into `compose.yaml` on ports `8081`, `8082`, and `8083`, with `X-Mock-Delay-Ms` and `X-Mock-Fail` fault-injection headers.
- **Automated tests in `PayLinkApi.Tests/Modules/BillerCatalog/` and `PayLinkApi.Tests/Modules/BillerIntegration/`:**
  - **Hard Case #2 (Timeout → Unknown):** Verified both at the adapter timeout boundary and end-to-end in `PaymentOrchestrationService`, confirming status becomes `UNKNOWN`, funds remain held, and `NextRetryAt` is scheduled.
  - **Hard Case #6 (Duplicate Callback):** Verified `TopUpNetCallbackService` completes once, ignores the second signed callback (`IGNORED_DUPLICATE`), and writes `CALLBACK_DUPLICATE_IGNORED` to `audit_logs`.
  - **Hard Case #8 (4th Biller + Resilience):** Verified adding `GasCoAdapter` via DI works without modifying existing modules and an ElectroCo `HttpRequestException` does not block `AquaCoAdapter`.
