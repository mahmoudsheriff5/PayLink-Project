# PayLink — Digital Bill-Payment & Wallet Backend (.NET 9 + MySQL 8 + RabbitMQ)

PayLink is a digital wallet and utility bill-payment backend built with **.NET 9**, **EF Core 9 + MySQL 8**, **RabbitMQ**, **Docker Compose**, and **GitHub Actions**.

## Quick Start (2 Commands)

Run the entire stack (API, MySQL 8, RabbitMQ, Notifications Worker, Reconciliation Worker, and 3 Mock Billers — ElectroCo v2, AquaCo XML, TopUpNet Async):

```bash
git clone https://github.com/mahmoudsheriff5/PayLink-Project.git && cd PayLink-Project
docker compose up --build
```

Once running:
- **PayLink API:** `http://localhost:8080`
- **OpenAPI Spec (Development):** `http://localhost:8080/openapi/v1.json`
- **Health Checks:** `http://localhost:8080/health` (liveness) and `http://localhost:8080/health/ready` (MySQL + RabbitMQ readiness)
- **RabbitMQ Management UI:** `http://localhost:15672` (`paylink` / `paylinkpass`)
- **Mock Billers:** ElectroCo v2 (`:8081`), AquaCo SOAP/XML (`:8082`), TopUpNet Async (`:8083`)

## Architecture & Modules

PayLink was built as a **Modular Monolith** and evolved so **Notifications** and **Reconciliation** run asynchronously as independent **RabbitMQ** worker containers:

| Module | Responsibilities | Design Pattern |
| :--- | :--- | :--- |
| **Accounts & Wallet** | Registration, JWT auth, verification levels, atomic ledger-backed wallets, top-ups, audit logs | Transactional Row Locking (`FOR UPDATE`) |
| **Fraud Checks** | Blocked account, single-tx min/max, daily limit, velocity (5 in 60s → 10 min block) | **Chain of Responsibility** |
| **Payment Processing** | Payment lifecycle, idempotency, orchestration, refund requests, support search, daily stats | **State Pattern** |
| **Fees & Commissions** | Fixed, percentage, tiered fees, biller promotions, 40% agent commission | **Strategy Pattern** |
| **Biller Catalog & Integration** | Dynamic biller/service catalog, ElectroCo v2 (piasters + HMAC-SHA256), AquaCo XML, TopUpNet async callbacks, Unknown retries | **Adapter + Factory**, **Command** |
| **Notifications & Reconciliation** | SMS/Push templates with 3x retry → `UNDELIVERED`, daily settlement CSV/JSON reconciliation | **Observer → RabbitMQ Pub-Sub Workers** |

## Running Tests & Coverage Locally

1. Start MySQL:
   ```bash
   docker compose up -d db
   ```
2. Run all unit & integration tests (including all 8 Hard Cases):
   ```bash
   dotnet test backend/PayLink.sln --collect:"XPlat Code Coverage"
   ```
   *(Migrations are automatically applied to `paylink_test` by `TestDatabaseBootstrap`.)*

## Local Deployment, Rollback & Load Testing

- **Deploy locally with health check & auto-rollback:**
  ```powershell
  ./scripts/deploy-local.ps1
  ```
- **Manual rollback to previous image tag:**
  ```powershell
  ./scripts/rollback-local.ps1
  ```
- **Performance Load Test (`NFR-02` — 100 payments/sec for 60s via k6):**
  ```bash
  MOCK_FAST_MODE=true docker compose up -d --build
  k6 run -e BASE_URL=http://localhost:8080 -e JWT_TOKEN=<token> -e SERVICE_ID=<guid> scripts/load-test.js
  ```

## Key Documentation
- [Requirements Pack](docs/Requirements.md) & [PlantUML Design Diagrams](docs/design/)
- [ADRs](docs/adr/): `ADR-002` (RabbitMQ Event-Driven Evolution), `ADR-003` (MySQL Data Ownership)
- [Deployment Options Comparison](docs/deployment-comparison.md)
- [AI Prompt Log](docs/prompt-log.md)
