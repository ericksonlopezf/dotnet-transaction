# ADR-036: Transaction Lifecycle Interceptors

- **Status:** Accepted
- **Date:** 2026-12-13
- **Authors:** Erickson Lopez (`ericksonlopezf@gmail.com`)

## Context

Multi-tenant SaaS architectures enforcing PostgreSQL Row-Level Security (RLS) with pooled `NpgsqlDataSource` connections must execute transaction-scoped session directives (such as `SELECT set_config('app.current_tenant', @tenantId, true)`) immediately after every physical `BEGIN TRANSACTION` and before any application query executes, without leaking tenant state back to the connection pool.

## Decision

We expose `ITransactionLifecycleInterceptor` in `EricksonLopez.Transaction.Abstractions` and invoke all registered interceptors sequentially in both eager (`TransactionManager`) and deferred (`DeferredTransactionContext`) physical transaction initialization:

1. **Fail-Closed Initialization**: If any interceptor throws an exception or cancels, the open `DbTransaction` is rolled back and disposed, owned `DbConnection` instances are disposed, and the failure propagates before any consumer delegate executes.
2. **Transaction-Local Scope**: Interceptors execute strictly inside the newly opened `DbTransaction` after dialect `ApplyReadOnlyModeAsync`, ensuring `set_config(..., is_local => true)` resets automatically on commit or rollback.

## Consequences

- Enables domain-agnostic multi-tenant RLS and session auditing without polluting Tier 0/Tier 1 packages with tenant domain concepts.
