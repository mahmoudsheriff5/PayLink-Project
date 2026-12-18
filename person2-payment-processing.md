# Person 2 — Payment Processing, Fees & Commissions Report

## Scope and ownership

Person 2's completed work covers the **Payment Processing** and **Fees & Commissions** modules, shared biller/event contracts, customer refund-request workflow, and the associated API controllers and examples. The EF Core migration `AddPerson2PaymentAndFeeEntities` adds the payment, payment-input, payment-status-history, refund-request, fee-rule, and promotion persistence.

## Fee strategies and agent commission

- Implemented fixed, percentage, and tiered fee strategies behind `IFeeCalculationStrategy` and `IFeeStrategyResolver`; `FeeCalculatorService` resolves the applicable strategy and fee configuration.
- Implemented agent commission calculation and crediting through `AgentCommissionService`, using the agent's configured rate and guarding against duplicate or inconsistent commission credits.
- Added administrator configuration for service fee rules and fee-waiver promotions. Fee-rule updates deactivate the previous active rule and record an audit entry; promotion creation validates the biller and date range.

## Payment lifecycle and orchestration

- Added a payment state machine with explicit states for initiated, funds held, sent to biller, unknown, failed, completed, rejected, and refunded payments. State changes are persisted as chronological `PaymentStatusHistory` records.
- `PaymentOrchestrationService` coordinates fraud checks, fee calculation, idempotency, wallet holds, biller submission, and outcome processing. Confirmed payments settle the hold and credit agent commission; refusal/failure releases held funds. A biller timeout or unresolved result is represented as `UNKNOWN` rather than being treated as a confirmed failure.
- The orchestration path supports asynchronous outcomes and status resolution through shared biller contracts and collaborators. Biller catalog/adapters and their registration are Person 3 ownership. The payment build and test results below do not constitute endpoint-by-endpoint runtime validation of those integrations.

## Shared contracts and API surface

- Added shared DTOs and interfaces for biller inquiry/payment, biller catalog and lookup, fee results, wallet operations, and payment-completed, payment-failed, and refund-completed events. These keep module boundaries explicit without making payment processing depend directly on biller-specific implementations or notification consumers.
- Added thin ASP.NET controllers for bill inquiry and payment, customer refund requests, support refund review, daily administrator payment statistics, and administrator fee configuration. Payment lookup by reference returns payment details and status history and permits the owner or authorized support staff.
- Added XML summaries and response metadata for controller actions, with OpenAPI generation configured in the API. `backend/PayLinkApi/PayLinkApi.http` contains example requests for inquiry, payment with an idempotency key, payment history, refund requests/review, daily statistics, fee-rule updates, and promotion management.

## Refund request workflow

Customers can request a refund for a completed payment and retrieve their request. Support staff can approve or reject pending requests. Approval credits the completed-payment refund through the wallet service, while request state checks prevent duplicate or invalid reviews; the workflow publishes the shared refund-completed event after a successful refund.

## Verification

- **Backend build:** succeeded with **0 warnings and 0 errors**.
- **Tests:** **107 passed** in the latest test run, performed after the controller documentation updates.
- Test coverage includes fee strategies/commission, payment state transitions and orchestration, fraud checks, wallet interactions, and refund-request cases. These results establish build and automated-test status; they do not prove that configured external biller or event-broker endpoints are reachable at runtime.

## Integration boundary and follow-up

The payment API's external dependencies must be implemented and registered by their owning workstreams: Person 3 for the biller catalog/adapters and Person 4 for the payment event publisher. The current repository contains later Person 3/Person 4 integration work, but Person 2's build and test evidence alone should not be presented as a runtime-readiness check for those dependencies. Validate endpoint wiring and external service configuration in the target deployment.

## Git history

| SHA | Relevant change |
|-----|-----------------|
| `1cd7e62` | Added shared contracts used across the payment workflow. |
| `6050661` | Added payment processing, fee calculation, commissions, refund requests, controllers, migration, tests, and `.http` examples. |
| `d9ee074` | Added payment history service and application-service registration. |
