# Migration Guide: v2.0.0 to v3.0.0

This guide covers all breaking changes, dependency upgrades, and new capabilities when migrating from `EricksonLopez.Transaction` **v2.0.0** to **v3.0.0**.

---

## 1. Summary of Breaking Changes

| ID | Package / Component | Change | Action Required |
|---|---|---|---|
| **BC-015** | `Transaction`, `Transaction.Result`, `Mediator`, `Testing` | Pre-commit cancellation enforcement (`combinedToken.ThrowIfCancellationRequested()` before `CommitAsync`) | Propagate `CancellationToken` cancellations cleanly and handle `OperationCanceledException` at the transaction boundary |
| **BC-016** | `EricksonLopez.Transaction` | `TransactionManager` constructor accepts optional 4th parameter `IEnumerable<ITransactionLifecycleInterceptor>? = null` (`ApiCompat CP0002`) | Recompile consuming assemblies against `3.0.0` (source-compatible) |
| **BC-017** | All Packages (`net10.0` / `netstandard2.0`), `Result`, `Mediator` | Pure `.NET 10 LTS` (`net10.0`), `EricksonLopez.Result` **`4.0.0`**, `EricksonLopez.Mediator` **`3.0.0`**, and `Mediator` transitive `Result`/`Logging` removal | Target `net10.0`, update upstream packages to `Result 4.0.0`/`Mediator 3.0.0`, add explicit `Transaction.Result` ref if needed |
| **BC-018** | `EricksonLopez.Transaction` (`OracleDialect`, `MySqlDialect`) | Removed trailing `;` in `OracleDialect` SQL statements (`ORA-00911` fix) and removed bare `catch {}` swallowing in `ApplyReadOnlyModeAsync` | Ensure Oracle/MySQL sessions permit `SET TRANSACTION READ ONLY`; read-only errors now fail closed instead of leaving transactions writable |
| **BC-019** | `EricksonLopez.Transaction.Mediator` | Relaxes `where TRequest : ITransactionalCommand` -> `notnull`; auto-wraps all `ICommand<TResponse>` unless opted out via `INonTransactionalCommand`; `[ActivatorUtilitiesConstructor]` 3-arg ctor | Mark non-DB / self-managed commands with `INonTransactionalCommand` or `INonAutoTransactionalCommand` |
| **BC-020** | `EricksonLopez.Transaction.Analyzers` (`ELT001`) | `ConnectionManipulationAnalyzer` flags `Open`/`OpenAsync`/`CloseAsync`, `Transaction` `Commit`/`Rollback`/`Dispose`, `using` disposal, `?.`, local aliases, and `IDeferredTransactionContext` | Remove manual disposal / lifecycle mutations on context-managed `DbConnection` and `DbTransaction` |
| **BC-021** | `TransactionManager`, `TransactionResultExtensions`, `TransactionPipelineBehavior` | Rejects `TransactionOptions.Timeout <= TimeSpan.Zero` (`!= InfiniteTimeSpan`) with `ArgumentOutOfRangeException` and enforces `Timeout` in `BeginAsync` | Supply strictly positive `TimeSpan` timeouts (`> TimeSpan.Zero`) or `Timeout.InfiniteTimeSpan` |
| **BC-022** | `SavepointTransactionScope`, `FakeTransaction`, `FakeTransactionManager` | Failed savepoint rollback/disposal poisons parent (`SetRollbackOnly`); strict `TransactionStateException` guards; `FakeTransactionManager` production parity | Do not swallow savepoint failures while expecting outer commit; align test doubles to `TransactionStateException` |
| **BC-023** | All 6 Dialect `*ErrorClassifier.IsTransient` | Never classifies `TransactionCommitException { IsAmbiguous: true }` or `TransactionPostCommitException` as transient (plus lock-timeout `55P03`/`53300`/`1222`/`ORA-30006`) | Route ambiguous commits through `PollyTransactionExtensions.HandleAmbiguousCommit()` reconciliation |
| **BC-024** | `DbContextTransactionExtensions`, `TransactionDapperExtensions` | `UseTransactionAsync` binds closed `DbConnection` or throws `InvalidOperationException` on conflicting open connection; Dapper rejects null/whitespace SQL | Keep `DbContext` closed or share ambient connection; pass non-whitespace SQL |

---

## 2. Pre-Commit Cancellation Enforcement (`BC-015`)

In `v2.0.0`, if a delegate swallowed `OperationCanceledException`, `ExecuteAsync` and `ExecuteResultAsync` proceeded to commit partial work. In `v3.0.0`, `combinedToken.ThrowIfCancellationRequested()` is enforced immediately before `CommitAsync`, guaranteeing rollback on cancellation.

```csharp
try
{
    await txManager.ExecuteAsync(async ctx =>
    {
        await DoWorkAsync(ctx, ct);
    }, cancellationToken: ct);
}
catch (OperationCanceledException)
{
    // Transaction rolled back cleanly before commit
}
```

---

## 3. `TransactionManager` Constructor Recompilation (`BC-016`)

`TransactionManager` adds an optional 4th constructor parameter (`IEnumerable<ITransactionLifecycleInterceptor>? lifecycleInterceptors = null`) to support `ADR-036` session lifecycle interceptors (e.g., PostgreSQL RLS `set_config`). Source callers remain compatible; pre-compiled binaries calling the 3-parameter `v2.0.0` constructor must be recompiled against `3.0.0`.

---

## 4. Pure `.NET 10 LTS` Runtime Floor & Upstream Ecosystem Upgrades (`BC-017`)

- All 14 runtime and testing packages now target **`.NET 10.0 LTS` (`net10.0`)** exclusively with unconditional `System.Threading.Lock` synchronization and zero legacy polyfills (`EricksonLopez.Transaction.Analyzers` continues targeting `netstandard2.0` for universal Roslyn IDE/compiler host compatibility).
- `EricksonLopez.Transaction.Result` and `EricksonLopez.Transaction.Mediator` now depend on **`EricksonLopez.Result` `4.0.0`** and **`EricksonLopez.Mediator` `3.0.0`**.
- `EricksonLopez.Transaction.Resilience` targets **`net10.0`** and supports both Polly v7 `PolicyBuilder` and Polly v8 `PredicateBuilder` / `PredicateBuilder<TResult>`.
- `EricksonLopez.Transaction.Analyzers` (`netstandard2.0`), `EricksonLopez.Transaction.EntityFrameworkCore` (`net10.0`), `EricksonLopez.Transaction.Mediator` (`net10.0`), and `EricksonLopez.Transaction.Resilience` (`net10.0`) ship their initial NuGet releases aligned at **`3.0.0`**.

---

## 5. `OracleDialect` & `MySqlDialect` Read-Only Enforcement (`BC-018`)

- `OracleDialect` omits trailing semicolons (`SET TRANSACTION READ ONLY`, `SAVEPOINT {name}`, `ROLLBACK TO SAVEPOINT {name}`) to prevent `ORA-00911` in `Oracle.ManagedDataAccess.Core`.
- `MySqlDialect` implements `IPreBeginTransactionDialect` so `SET TRANSACTION READ ONLY;` executes prior to `BEGIN` (preventing `ERROR 1568`).
- Both dialects fail closed when `ApplyReadOnlyModeAsync` errors rather than silently continuing in read-write mode.

---

## 6. Mediator, Analyzer, Validation, Classifier & ORM Integration (`BC-019` to `BC-024`)

- **Mediator Convention (`BC-019`)**: `TransactionPipelineBehavior<TRequest, TResponse>` now automatically wraps every CQRS `ICommand<TResponse>` (as well as `ITransactionalCommand`). Commands that execute external HTTP I/O, CPU-bound cryptography, or explicit `TransactionManager` scopes must implement `INonTransactionalCommand` or `INonAutoTransactionalCommand` (or `IDeferredTransactionalCommand` to defer connection acquisition until the first SQL call).
- **Roslyn Analyzer `ELT001` (`BC-020`)**: `ConnectionManipulationAnalyzer` enforces `ELT001` (`DiagnosticSeverity.Error`) across `using`/`await using` statements, local aliases, `ctx.Transaction`/`ActiveTransaction`, and `Open`/`OpenAsync`/`CloseAsync` calls. Remove manual lifecycle mutations against context-managed ADO.NET primitives.
- **Timeout, State & Classifier Guarantees (`BC-021` to `BC-023`)**: Ensure `TransactionOptions.Timeout > TimeSpan.Zero` (`!= Timeout.InfiniteTimeSpan`); avoid swallowing failed savepoint rollbacks while expecting outer transactions to commit; route `TransactionCommitException { IsAmbiguous: true }` through `PollyTransactionExtensions.HandleAmbiguousCommit()` instead of provider `IsTransient` blind retries.
- **EF Core & Dapper (`BC-024`)**: Ensure `DbContext` does not hold a different open `DbConnection` before calling `dbContext.UseTransactionAsync(ctx)` and pass non-whitespace SQL strings to `TransactionDapperExtensions`.

---

## 7. New Features in `v3.0.0`

- **Deferred Connection & Transaction Acquisition (`ADR-034`)**: `TransactionOptions.Deferred`, `IDeferredTransactionContext`, `IDeferredTransactionUnitOfWork`, and `PostgreSqlTransactionManager` (`DeferAcquisitionByDefault`).
- **Autonomous Transactions (`ADR-035`)**: `IAutonomousTransactionRunner` and `TransactionOptions.Autonomous` for durable audit/lockout writes surviving outer rollbacks.
- **Session Lifecycle Interceptors (`ADR-036`)**: `ITransactionLifecycleInterceptor` for atomic multi-tenant RLS setup on physical transaction opening.
- **Declarative Mediator Policies (`ADR-037`)**: `IDeferredTransactionalCommand`, `INonAutoTransactionalCommand`, `ICommitOnFailureCommand`, `IConditionalCommitCommand<TResponse>`, and `TransactionPipelineOptions`.
