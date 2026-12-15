# ADR-003: Shared MySQL Data Ownership and Financial Consistency

- **Status:** Accepted
- **Date:** 2026-12-14
- **Decision owners:** Person 1 — Domain & Data Lead

## Context

PayLink is currently delivered as a modular monolith. Accounts & Wallet and Fraud Checks own the identity, customer, agent, administrator, support, system-limit, wallet, top-up, ledger, and audit data. Other modules must integrate with these contracts without directly changing wallet balances.

Financial operations require atomic updates to wallet balance projections, immutable ledger entries, and audit events. Concurrent requests must not spend the same available balance, and retries must not duplicate a financial movement.

## Decision

Use one MySQL 8 database managed through the API's EF Core `PayLinkDbContext`, with logical ownership by module. Person 1 owns the ten tables listed above. Cross-module access is exposed through shared interfaces and DTOs; modules must not update another module's tables or wallet balances directly.

For financial mutations:

1. Begin a database transaction.
2. Lock the wallet row using `SELECT ... FOR UPDATE`.
3. Validate ownership, status, amount and idempotency.
4. Update the wallet balance projection and append immutable ledger entries.
5. Write the audit record through `IAuditLogService` using the same scoped DbContext and transaction.
6. Commit only after all writes succeed.

Use unique database indexes for idempotency keys as the final protection against duplicate requests. Use `decimal` with two fractional digits for money and `CHAR(36)` for GUID identifiers. Apply EF Core migrations before the application seeds reference data.

Fraud validation is composed as a Chain of Responsibility: account restrictions, single-payment limits, daily limits, then velocity limits. Each handler reads current customer/configuration data from the shared database; limit updates therefore take effect without redeployment.

## Alternatives considered

### Database per service

Rejected for the current phase. It would require distributed transactions or compensating workflows for wallet, ledger, and audit consistency, increasing operational complexity before the modules have been separated into independently deployed services.

### Shared database without logical ownership

Rejected. It would allow modules to couple themselves to internal tables and bypass wallet/ledger invariants.

### Optimistic concurrency only

Rejected as the primary wallet protection. Row-level locking provides a direct serialization point for concurrent debits and holds in MySQL. Unique idempotency indexes remain required for retry safety.

## Consequences

- **Positive:** Financial updates and their ledger/audit evidence can commit or roll back atomically.
- **Positive:** Wallet locking prevents concurrent debits from overspending the same balance.
- **Positive:** Logical table ownership preserves modular boundaries while keeping deployment simple.
- **Trade-off:** The shared database is a deployment and scaling boundary; future service extraction will require explicit integration contracts and data migration.
- **Trade-off:** Long-running transactions must be avoided to reduce lock contention.

## Verification

The repository includes MySQL integration tests for wallet holds, withdrawals, idempotency and concurrent operations. These must be run against the isolated `PAYLINK_TEST_CONNECTION` database. The application applies EF Core migrations before seeding. The Chain of Responsibility has focused handler tests plus the existing fraud-service integration suite.
