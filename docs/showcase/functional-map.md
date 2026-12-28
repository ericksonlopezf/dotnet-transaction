# EricksonLopez.Transaction — Invariant-Driven Functional Map

> **Copyright © Erickson Lopez. MIT License.**  
> **Author:** Erickson Lopez (`ericksonlopezf@gmail.com`)  
> **Repository:** [github.com/ericksonlopezf/dotnet-transaction](https://github.com/ericksonlopezf/dotnet-transaction)  
> **Architectural Archetype:** Archetype II — Mediation, Cross-Cutting State, Security, Resilience, and Data  
> **Source of Truth:** [`docs/showcase/api-inventory.md`](api-inventory.md)

---

## 1. Archetype II End-to-End Execution Pipeline

`EricksonLopez.Transaction` implements Archetype II across six deterministic stages connecting CQRS mediation, ambient `AsyncLocal` boundary coordination, lazy or eager resource acquisition, relational persistence, telemetry/audit wrapping, and state-machine disposal:

```mermaid
flowchart LR
    S1["Stage 1: Application Entry and Scope Resolution"] --> S2["Stage 2: Mediator Pipeline and Policy Guard"]
    S2 --> S3["Stage 3: Resource Acquisition (Eager or Deferred)"]
    S3 --> S4["Stage 4: Core SQL Execution (Dapper and EF Core)"]
    S4 --> S5["Stage 5: Telemetry, Enlistments and Result Evaluation"]
    S5 --> S6["Stage 6: State Machine Transition and Disposal"]
```

---

## 2. Five Formal Invariant Axes

### 2.1. Caller Preconditions
- **Boundary Ownership**: Application services, mediator handlers, or `IDeferredTransactionUnitOfWork` callers own transaction boundaries; repositories receive `ITransactionContext` and must never call `Open*`, `Close*`, `Dispose*`, `ChangeDatabase*`, `BeginTransaction*`, `Commit*`, or `Rollback*` on `ITransactionContext.Connection` or `ITransactionContext.Transaction` (enforced at compile time by `ConnectionManipulationAnalyzer` `ELT001`).
- **Valid Timeout Budget**: When `TransactionOptions.Timeout` is specified, it must be strictly greater than `TimeSpan.Zero` (or `Timeout.InfiniteTimeSpan`); invalid values fail fast with `ArgumentOutOfRangeException`.
- **Suppressed Scope Contract**: Context-receiving delegates (`ExecuteAsync(Func<ITransactionContext, Task>, ...)` and `ExecuteResultAsync(Func<ITransactionContext, Task<Result>>, ...)`) reject `NestedTransactionBehavior.Suppress` with `InvalidOperationException`; callers must use parameterless overloads when suppressing ambient flow.
- **Savepoint Identifiers**: Explicit savepoint names must be non-empty ASCII `[a-zA-Z0-9_]` up to 128 characters; descriptive `TransactionOptions.TransactionName` values passed to `UseSavepoint` are automatically sanitized into valid identifiers.

### 2.2. Atomicity and Consistency Boundary
- **Single-Connection ACID Boundary**: Root `TransactionManager` scopes bind one `DbConnection` and one `DbTransaction` via `AsyncLocal` (`CurrentContext`) across all participating repositories, `TransactionDapperExtensions`, and `DbContextTransactionExtensions.UseTransactionAsync`.
- **Four Nested Scope Semantics**:
  - `NestedTransactionBehavior.UseSavepoint` (default): Isolates nested failures via SQL `SAVEPOINT` / `ROLLBACK TO` / `RELEASE`, keeping the outer transaction healthy when caught.
  - `NestedTransactionBehavior.JoinExisting`: Shares the outer physical transaction; inner rollback or disposal without commit calls `SetRollbackOnly(...)` on the outer context, preventing partial commits.
  - `NestedTransactionBehavior.RequireNew`: Suspends the ambient scope node and opens an independent physical connection and transaction (used by `AutonomousTransactionRunner` for durable audit/lockout persistence).
  - `NestedTransactionBehavior.Suppress`: Suspends ambient `CurrentContext` (`null`) while preserving stack restoration on scope exit.
- **Pre-Begin Read-Only Ordering**: `MySqlDialect` implements `IPreBeginTransactionDialect` to emit `SET TRANSACTION READ ONLY;` before `BeginTransactionAsync`; `OracleDialect` and `PostgreSqlDialect` apply it immediately post-begin and fail closed on error.

### 2.3. Failure Model (`Result` / `Error` vs Guard Exceptions & Commit Ambiguity)
- **Guard Exceptions (Contract Violations)**: `ArgumentNullException`, `ArgumentException`, `ArgumentOutOfRangeException`, `ObjectDisposedException`, `TransactionStateException`, and `InvalidOperationException` signal programming errors or invalid lifecycle calls.
- **Expected Functional Failures (`EricksonLopez.Result`)**: `TransactionResultExtensions.ExecuteResultAsync` and `TransactionPipelineBehavior<TRequest, TResponse>` inspect `IResultOutcome.IsSuccess` without throwing exceptions; failures trigger physical `RollbackAsync` unless `TransactionOptions.CommitOnFailure`, `ICommitOnFailureCommand`, or `IConditionalCommitCommand<TResponse>.ShouldCommit` permits commit (and `IsRollbackOnly` is `false`).
- **Commit Ambiguity & Post-Commit Separation**:
  - Failures during `BeforeCommitAsync` or pre-dispatch validation raise `TransactionCommitException` with `IsAmbiguous = false` (safe for outer retry).
  - Socket/timeout failures after `COMMIT` dispatch raise `TransactionCommitException` with `IsAmbiguous = true`; all 6 `*ErrorClassifier.IsTransient` methods return `false` for ambiguous commits and `TransactionPostCommitException`, requiring idempotency reconciliation via `PollyTransactionExtensions.HandleAmbiguousCommit`.
  - Failures in `AfterCommitAsync` after durable database commit throw `TransactionPostCommitException` while preserving `TransactionState.Committed`.

### 2.4. Temporal Semantics (Timeouts, Lazy Deferral, Cancellation)
- **Linked Cooperative Timeouts**: `TransactionManager`, `AutonomousTransactionRunner`, `TransactionPipelineBehavior`, `TransactionResultExtensions`, and `FakeTransactionManager` merge caller `CancellationToken` with `TransactionOptions.Timeout`, throwing `TransactionTimeoutException` when the deadline elapses before caller cancellation.
- **Pre-Commit Cancellation Barrier**: `combinedToken.ThrowIfCancellationRequested()` executes immediately before `CommitAsync`, preventing swallowed `OperationCanceledException` instances inside delegates from committing partial state.
- **Deferred Connection Acquisition (`DeferAcquisition = true`)**: `DeferredTransactionContext` delays connection checkout, `BEGIN TRANSACTION`, and `ITransactionLifecycleInterceptor.OnTransactionOpenedAsync` until the first SQL command (`TransactionDapperExtensions`, `DbContext.UseTransactionAsync`), savepoint creation, or `EnsureMaterializedAsync` / `IDeferredTransactionUnitOfWork.EnsureTransactionAsync`. If zero DB operations execute, zero pooled connections are checked out.

### 2.5. Safety and Liveness Guarantees Under Concurrency
- **Lock-Free CAS State Machine**: `TransactionStateMachine` uses atomic compare-and-swap transitions (`Created` -> `Active` -> `Committed` | `RolledBack` | `Failed` -> `Disposed`); `Committed` cannot transition to `Failed`.
- **Single-Execution Deferred Materialization**: `DeferredTransactionContext` and `DeferredTransactionUnitOfWork` synchronize materialization with `SemaphoreSlim`, preventing duplicate physical connections or interceptor races while allowing reentrant SQL inside `ITransactionLifecycleInterceptor`.
- **Leak-Proof Teardown**: `AmbientTransactionScope.DisposeAsync` restores the parent `AsyncLocal` node before awaiting physical disposal, auto-rolls back uncommitted `Active` transactions, and respects `TransactionOptions.OwnsConnection`.

---

## 3. Per-Transition Contract Matrix

| Stage Transition | Input Contract | Responsible Component | Observable Mutation / Side Effect | Output Contract |
|---|---|---|---|---|
| `1 -> 2` Application Entry to Pipeline | `TRequest`, `TNext`, `CancellationToken` | `TransactionPipelineBehavior<TRequest, TResponse>` | Evaluates `IsTransactionalRequest(request)` (`ITransactionalCommand` / `ICommand<TResponse>` minus `INonTransactionalCommand`), resolves `ITransactionalCommandOptions` or `IDeferredTransactionalCommand` / `TransactionPipelineOptions` | `TransactionOptions?` + merged `CancellationToken` |
| `2 -> 3` Boundary & Resource Acquisition | `TransactionOptions?`, `CancellationToken` | `TransactionManager` / `PostgreSqlTransactionManager` | Pushes `AmbientScopeNode`; creates `DeferredTransactionContext` or opens `DbConnection` via `IDbConnectionFactory`, begins `DbTransaction`, applies `IDatabaseDialect`, runs `ITransactionLifecycleInterceptor.OnTransactionOpenedAsync` | `ITransaction` (`AmbientTransactionScope`) + `ITransactionContext` |
| `3 -> 4` SQL & Hybrid Persistence | `ITransactionContext`, SQL / `DbContext` | `TransactionDapperExtensions` / `DbContextTransactionExtensions` | Materializes `IDeferredTransactionContext` if needed; binds `CommandDefinition` or enlists `DbContext` via `UseTransactionAsync`; enforces `ELT001` safety | Affected rows, `IEnumerable<T>`, `GridReader`, `IDataReader`, or EF changes |
| `4 -> 5` Telemetry, Enlistments & Outcome | `TResponse` (`IResultOutcome`) / `Exception` | `TransactionDiagnostics` / `ITransactionEnlistment` / `TransactionResultExtensions` | Emits `Activity` tags (redacting `transaction.id`/`transaction.name` when `SanitizeTelemetryMetadata = true`), runs `BeforeCommitAsync`, updates `Meter` counters | Commit eligibility decision or `RollbackAsync` |
| `5 -> 6` State Transition & Disposal | `ITransaction` (`Active` / `Committed` / `RolledBack` / `Failed`) | `PhysicalTransaction` / `TransactionStateMachine` / `SavepointTransactionScope` | Executes physical `COMMIT` / `ROLLBACK`, triggers `AfterCommitAsync` or `AfterRollbackAsync` / `OnExceptionAsync`, restores `AsyncLocal` parent, disposes `DbConnection` if `OwnsConnection == true` | Terminal `TransactionState.Disposed` (or `TransactionCommitException` / `TransactionPostCommitException`) |

---

## 4. Runtime Sequence & State Lifecycle Diagrams

```mermaid
sequenceDiagram
    autonumber
    participant Caller as "Application / Mediator Handler"
    participant Pipe as "TransactionPipelineBehavior<TRequest, TResponse>"
    participant TM as "ITransactionManager"
    participant UoW as "IDeferredTransactionUnitOfWork"
    participant Ctx as "IDeferredTransactionContext"
    participant Hook as "ITransactionLifecycleInterceptor"
    participant DB as "IDbConnectionFactory / DbTransaction"

    Caller->>Pipe: "Handle(request, next, ct)"
    Pipe->>TM: "BeginAsync(TransactionOptions.Deferred, combinedToken)"
    TM-->>Pipe: "AmbientTransactionScope (Deferred)"
    Pipe->>Caller: "Invoke next()"
    Caller->>UoW: "EnsureTransactionAsync(ct)"
    UoW->>Ctx: "EnsureMaterializedAsync(ct)"
    Ctx->>DB: "CreateConnectionAsync() and BeginTransactionAsync()"
    Ctx->>Hook: "OnTransactionOpenedAsync(context, ct)"
    Caller->>DB: "Dapper ExecuteAsync / EF UseTransactionAsync"
    Caller-->>Pipe: "IResultOutcome (IsSuccess)"
    Pipe->>TM: "CommitAsync(combinedToken)"
    TM->>DB: "Physical CommitAsync() and DisposeAsync()"
```

```mermaid
stateDiagram-v2
    [*] --> Created: "Transaction handle allocated"
    Created --> Active: "BeginAsync (Eager or Deferred)"
    Active --> Active: "CreateSavepointAsync / Enlist"
    Active --> Committed: "CommitAsync succeeds"
    Active --> RolledBack: "RollbackAsync or DisposeAsync without commit"
    Active --> Failed: "Commit or Rollback throws before completion"
    Committed --> Disposed: "DisposeAsync (OwnsConnection check)"
    RolledBack --> Disposed: "DisposeAsync (OwnsConnection check)"
    Failed --> Disposed: "DisposeAsync (OwnsConnection check)"
    Disposed --> [*]
```
