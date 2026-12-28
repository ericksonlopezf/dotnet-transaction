# Level 11: Comprehensive Public API Coverage Gate

> **Level:** 11 | **Category:** CoverageGate | **Executable Reference:** [`Level11_ComprehensiveCoverage.cs`](../../samples/Showcase/Levels/Level11_ComprehensiveCoverage.cs)

---

## 1. Purpose & Gate Scope

Level 11 guarantees **100.00% AST and semantic public API coverage** across all 15 `src/` packages (`67` public types, `49` scanner-tracked methods, plus every secondary overload, constructor, options property, enum member, exception constructor, and Roslyn analyzer contract) without cluttering introductory Levels 00–10.

---

## 2. Deferred Acquisition, Lifecycle Interceptors & Ownership

- **`IDeferredTransactionContext` & `TransactionOptions.Deferred`**: Delays physical `DbConnection` checkout and `BEGIN TRANSACTION` until `EnsureMaterializedAsync` or the first Dapper / EF Core SQL operation. Zero connections are acquired if no SQL runs.
- **`ITransactionLifecycleInterceptor.OnTransactionOpenedAsync`**: Runs deterministically once per physical open across both eager and deferred scopes (supporting reentrant SQL for PostgreSQL RLS `set_config(..., true)`).
- **`TransactionOptions.OwnsConnection = false`**: Keeps externally managed connections open after scope disposal.
- **`IDeferredTransactionUnitOfWork` / `DeferredTransactionUnitOfWork`**: Exercises `EnsureTransactionAsync`, `CommitOwnedTransactionAsync`, `BeginExplicitTransactionAsync`, `OwnedTransaction`, `HasMaterializedTransaction`, `CurrentContext`, `Dispose`, and `DisposeAsync`.

```csharp
await using var uow = new DeferredTransactionUnitOfWork(manager);
ITransactionContext ctx = await uow.EnsureTransactionAsync(cancellationToken);
await ctx.ExecuteAsync("INSERT INTO uow_items (id) VALUES ('uow-1');", cancellationToken: cancellationToken);
await uow.CommitOwnedTransactionAsync(cancellationToken);
```

---

## 3. Autonomous Transactions & In-Memory Test Doubles

- **`IAutonomousTransactionRunner` / `AutonomousTransactionRunner`**: Exercises all 4 `ExecuteAsync` overloads with forced `NestedTransactionBehavior.RequireNew`.
- **`FakeAutonomousTransactionRunner`**: Exercises constructor `(FakeTransactionManager?)`, `AutonomousTransactions`, and all 4 `ExecuteAsync` overloads.

---

## 4. Mediator Policies, Polly v8, PostgreSQL Manager & Roslyn `ELT001`

- **Mediator Policies**: Demonstrates `TransactionPipelineOptions.DeferAcquisitionByDefault`, `AddTransactionPipelineBehavior(Action<TransactionPipelineOptions>)`, `TransactionPipelineBehavior.IsTransactionalRequest`, `INonTransactionalCommand`, `INonAutoTransactionalCommand`, `IDeferredTransactionalCommand`, `ICommitOnFailureCommand`, `IConditionalCommitCommand<TResponse>`, and `TransactionOptions.CommitOnFailure`.
- **PostgreSQL Specialization**: Demonstrates `PostgreSqlTransactionManager`, `PostgreSqlTransactionOptions`, all 4 `AddPostgreSqlTransaction` overloads, both `PostgreSqlConnectionFactory` constructors, and `LockNotAvailableSqlState` / `TooManyConnectionsSqlState`.
- **Polly v8**: Exercises `PredicateBuilder.HandleAmbiguousCommit()` and `PredicateBuilder<TResult>.HandleAmbiguousCommit()`.
- **Roslyn Analyzer `ELT001`**: Wired via `OutputItemType="Analyzer" ReferenceOutputAssembly="false"` in `EricksonLopez.Transaction.Showcase.csproj` to reject manual `DbConnection`/`DbTransaction` lifecycle mutations at compile time.
