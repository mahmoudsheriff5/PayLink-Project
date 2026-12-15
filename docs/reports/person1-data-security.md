# Person 1 — Data, Security and Financial Integrity Report

## Scope and ownership

Person 1 owns the Accounts & Wallet and Fraud Checks modules and the following ten MySQL tables: `users`, `customers`, `agents`, `admins`, `support_employees`, `system_limit_configs`, `wallets`, `wallet_top_ups`, `ledger_entries`, and `audit_logs`.

## Persistence design

The API uses EF Core with Pomelo for MySQL 8. GUID keys are mapped to `CHAR(36)` and monetary values use `decimal` with two fractional digits. Wallet balances are projections; each movement must also append immutable ledger entries. The initial EF Core migration defines the Person 1 schema. The API applies migrations before idempotent reference-data and development-account seeding.

## Financial consistency

Wallet mutation methods execute in database transactions and acquire a row lock with `SELECT ... FOR UPDATE`. Idempotency keys are protected by unique indexes. The shared `IAuditLogService` writes through the same scoped DbContext, so its `SaveChangesAsync` participates in the caller's transaction. A failure before commit rolls back the wallet, ledger, and audit writes together.

## Authentication and authorization

JWT bearer validation checks issuer, audience, expiry and signing key. Customer, agent, support and administrator identities receive role-specific tokens. Agent login is available at `POST /api/auth/agent/login`. Wallet endpoints require a `CUSTOMER` role and compare the requested customer ID with the `customer_id` claim before returning balances, ledger history, or accepting card top-up/withdrawal requests. Agent cash deposits use `POST /api/agents/{agentId}/customers/{customerId}/cash-top-ups`, require an `AGENT` role, and compare the route ID with the signed `agent_id` claim. Support and administrator actions derive the acting employee/admin ID from signed claims rather than trusting a caller-supplied actor ID.

Agent cash top-ups use a separate `AGENT`-role endpoint; the acting agent ID is taken from the signed `agent_id` claim and must match the route. Customer-authenticated top-ups are restricted to simulated card payments. Also verify that production secrets are supplied through a secret store/environment and that database credentials have only the permissions required by migrations/deployment policy.

## Fraud protection

Fraud validation uses a Chain of Responsibility with four ordered handlers: account restrictions, single-payment bounds, daily usage, and rolling-window velocity. The service locks the customer row and records the initiated attempt before invoking the velocity handler. Live `system_limit_configs` are read during evaluation. Exceeding velocity creates a temporary block and an audit event.

## Tests and evidence

The repository contains MySQL integration tests for wallet holds, releases, settlements, top-ups, withdrawals, audit logging, idempotency, and concurrent wallet operations, plus fraud-check integration tests and focused chain-handler tests. Run them with `PAYLINK_TEST_CONNECTION` pointed at an isolated MySQL 8 test database. The required hard case is two concurrent 300 EGP holds against 400 EGP: exactly one succeeds and the available balance never becomes negative.

The test source files demonstrate test coverage, but the required three separate Git commits showing Red → Green → Refactor must be evidenced by repository history; do not claim those commits exist unless `git log` confirms them. Likewise, coverage must be measured by the CI report rather than inferred from a passing test count.

## Operational notes

- Run migrations before seeding or accepting traffic.
- Keep production JWT signing keys and database credentials out of source control.
- Use a dedicated isolated MySQL database for integration tests.
- Reconcile wallet balance projections against ledger sums regularly using [`docs/sql/wallet-ledger-reconciliation.sql`](../sql/wallet-ledger-reconciliation.sql). The query returns only wallets whose available or held projection differs from the ledger; discrepancies must be investigated, not silently repaired.
