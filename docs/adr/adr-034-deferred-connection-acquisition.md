# ADR-034: Deferred Connection and Transaction Acquisition

- **Status:** Accepted
- **Date:** 2026-12-13
- **Authors:** Erickson Lopez (`ericksonlopezf@gmail.com`)

## Context

Authentication, payment gateway pre-authorization, and external anti-fraud workflows frequently execute CPU-intensive key-derivation functions (such as Argon2id) or high-latency external HTTP calls before touching a relational database. Opening a physical `DbConnection` and issuing `BEGIN TRANSACTION` at the start of the command holds a pooled connection idle-in-transaction for hundreds of milliseconds, causing connection pool exhaustion under concurrent load.

## Decision

We introduce opt-in deferred physical acquisition through `TransactionOptions.DeferAcquisition` (`TransactionOptions.Deferred`), `IDeferredTransactionContext`, `IDeferredTransactionUnitOfWork` (`DeferredTransactionUnitOfWork`), and `PostgreSqlTransactionOptions.DeferAcquisitionByDefault`:

1. **Zero Unmaterialized Checkout (`INV-12`)**: If a deferred transaction commits, rolls back, or disposes before executing any SQL command, savepoint, or `EnsureMaterializedAsync`, zero calls are made to `IDbConnectionFactory.CreateConnectionAsync`.
2. **Async-First Adapter Materialization**: First-party adapters (`TransactionDapperExtensions` and `DbContextTransactionExtensions.UseTransactionAsync`) await `IDeferredTransactionContext.EnsureMaterializedAsync` asynchronously before accessing `Connection` or `Transaction`.
3. **Reentrancy-Safe Interceptor Gate**: Materialization transitions through an internal `AsyncLocal`-aware state so `ITransactionLifecycleInterceptor.OnTransactionOpenedAsync` can execute SQL via Dapper reentrantly on the opening flow while concurrent threads remain gated until session initialization completes.

## Consequences

- Prevents connection pool starvation during pre-database validation and hashing phases.
- Synchronous callers accessing `context.Connection` or `context.Transaction` directly prior to async materialization fall back to synchronous materialization; consumers should prefer async Dapper/EF Core extensions or `await deferred.EnsureMaterializedAsync(ct)`.
