# Public API Reference: EricksonLopez.Transaction

> **Copyright © Erickson Lopez. MIT License.**  
> **Target Framework:** .NET 10.0 LTS (`net10.0`; `EricksonLopez.Transaction.Analyzers` targets `netstandard2.0`) | **C# 14** | **Native AOT:** Compatible (`Abstractions`, `Transaction`, `Result`, `Sqlite`, `SqlServer`, `Testing`); Partial AOT exemptions in reflection-dependent driver/integration packages (`Dapper`, `EntityFrameworkCore`, `Mediator`, `Resilience`, `PostgreSql`, `MySql`, `MariaDb`, `Oracle`)  
> **Source of Truth:** Derived strictly from `src/` AST and [`docs/showcase/api-inventory.md`](showcase/api-inventory.md). Zero phantom APIs.

---

## `EricksonLopez.Transaction.ITransactionManager.ExecuteAsync`

### 1. Signature
```csharp
public interface ITransactionManager
{
    ITransactionContext? CurrentContext { get; }

    Task<ITransaction> BeginAsync(
        TransactionOptions? options = null,
        CancellationToken cancellationToken = default);

    Task ExecuteAsync(
        Func<ITransactionContext, Task> operation,
        TransactionOptions? options = null,
        CancellationToken cancellationToken = default);

    Task ExecuteAsync(
        Func<Task> operation,
        TransactionOptions? options = null,
        CancellationToken cancellationToken = default);

    Task<TResult> ExecuteAsync<TResult>(
        Func<ITransactionContext, Task<TResult>> operation,
        TransactionOptions? options = null,
        CancellationToken cancellationToken = default);

    Task<TResult> ExecuteAsync<TResult>(
        Func<Task<TResult>> operation,
        TransactionOptions? options = null,
        CancellationToken cancellationToken = default);
}
```

### 2. Parameters
| Parameter | Type | Description | Invariants / Constraints | Default |
|---|---|---|---|---|
| `operation` | `Func<ITransactionContext, Task>` / `Func<Task>` / `Func<..., Task<TResult>>` | Asynchronous transactional delegate executed within the transaction scope. | Must not be `null` (throws `ArgumentNullException`); context-receiving overloads throw `InvalidOperationException` when paired with `NestedTransactionBehavior.Suppress`. | None (Required) |
| `options` | `TransactionOptions?` | Controls isolation level, timeout, deferral, connection ownership, and nesting behavior. | When non-null, `Timeout` (if specified) must be `> TimeSpan.Zero` (throws `ArgumentOutOfRangeException`). | `null` (`TransactionOptions.Default`) |
| `cancellationToken` | `CancellationToken` | Cooperative cancellation token merged with `options.Timeout`. | Checked prior to execution and prior to durable commit. | `default` |

### 3. Returns
Returns `Task` or `Task<TResult>` completing after physical commit (or savepoint/scope release) succeeds. Parameterless overloads return the delegate result after enforcing `combinedToken.ThrowIfCancellationRequested()` prior to commit.

### 4. Exceptions & Failure Contracts
- Guard exceptions: `ArgumentNullException` (`operation` is `null`), `ArgumentOutOfRangeException` (`Timeout <= TimeSpan.Zero`), `InvalidOperationException` (context-receiving overload used with `NestedTransactionBehavior.Suppress`).
- Operational exceptions: `TransactionTimeoutException` when timeout expires; `TransactionCommitException` (`IsAmbiguous` indicates uncertain post-dispatch commit); `TransactionPostCommitException` when `AfterCommitAsync` throws after durable commit. For functional `Result` / `Error` handling without exceptions, use `TransactionResultExtensions.ExecuteResultAsync`.

### 5. Remarks
`TransactionManager` propagates the active `ITransactionContext` across asynchronous call stacks using `AsyncLocal` scope nodes. `TransactionOptions.Default` is a shared zero-allocation singleton. 100% Native AOT and trimming compatible.

### 6. Basic Example
```csharp
using System.Threading;
using System.Threading.Tasks;
using EricksonLopez.Transaction;
using EricksonLopez.Transaction.Dapper;

public static Task CreditAccountAsync(ITransactionManager manager, string id, decimal amount, CancellationToken ct) =>
    manager.ExecuteAsync(
        async ctx => await ctx.ExecuteAsync(
            "UPDATE accounts SET balance = balance + @amount WHERE id = @id;",
            new { id, amount },
            cancellationToken: ctx.CancellationToken),
        TransactionOptions.Default,
        ct);
```

### 7. Advanced Example
```csharp
using System;
using System.Threading;
using System.Threading.Tasks;
using EricksonLopez.Transaction;
using EricksonLopez.Transaction.Dapper;

public static async Task<int> ExecuteWithSavepointFallbackAsync(ITransactionManager manager, CancellationToken ct)
{
    return await manager.ExecuteAsync(async outer =>
    {
        try
        {
            await manager.ExecuteAsync(
                async inner => await inner.ExecuteAsync("INSERT INTO optional_log VALUES ('step');", cancellationToken: inner.CancellationToken),
                new TransactionOptions { NestedBehavior = NestedTransactionBehavior.UseSavepoint, Timeout = TimeSpan.FromSeconds(5) },
                outer.CancellationToken);
        }
        catch (InvalidOperationException)
        {
            // Outer transaction remains healthy
        }

        return await outer.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM accounts;", cancellationToken: outer.CancellationToken);
    }, TransactionOptions.Default, ct);
}
```

### 8. Best Practices
- Inject `ITransactionManager` as a scoped service in Application Layer use cases rather than repositories.
- Pass `context.CancellationToken` into downstream SQL and Dapper calls so timeouts abort in-flight queries.

### 9. Performance Profile
Zero-allocation options lookup with `TransactionOptions.Default`; ~3% overhead over raw `DbTransaction` with lock-free CAS state machine transitions.

### 10. Common Errors
- Passing `NestedTransactionBehavior.Suppress` to `ExecuteAsync(Func<ITransactionContext, Task>)` throws `InvalidOperationException`; use `ExecuteAsync(Func<Task>)` instead.

### 11. When to Use
Use for all scoped multi-step writes, nested savepoints, and ambient repository coordination.

### 12. When NOT to Use
Do not use when handlers return `Result` / `Result<T>` values and expect automatic rollback on `Result.IsFailure`; use `TransactionResultExtensions.ExecuteResultAsync` instead.

---

## `EricksonLopez.Transaction.ITransaction.CommitAsync`

### 1. Signature
```csharp
public interface ITransaction : IAsyncDisposable
{
    Guid TransactionId { get; }
    ITransactionContext Context { get; }
    TransactionState State { get; }

    Task CommitAsync(CancellationToken cancellationToken = default);
    Task RollbackAsync(CancellationToken cancellationToken = default);
    Task<ISavepoint> CreateSavepointAsync(string name, CancellationToken cancellationToken = default);
}
```

### 2. Parameters
| Parameter | Type | Description | Invariants / Constraints | Default |
|---|---|---|---|---|
| `cancellationToken` | `CancellationToken` | Cooperative cancellation token checked before `BeforeCommitAsync` and physical commit. | Once physical `DbTransaction.CommitAsync` is dispatched, ambiguous transport failures throw `TransactionCommitException` with `IsAmbiguous = true`. | `default` |

### 3. Returns
Returns a `Task` that completes after `BeforeCommitAsync` enlistments, physical `DbTransaction.CommitAsync`, and `AfterCommitAsync` enlistments complete.

### 4. Exceptions & Failure Contracts
- `ObjectDisposedException`: Transaction already disposed.
- `TransactionStateException`: `State != TransactionState.Active` (e.g., already committed or rolled back).
- `TransactionCommitException`: Thrown when `IsRollbackOnly` is `true` (`IsAmbiguous = false`) or when physical commit fails (`IsAmbiguous = true` if dispatched over socket).
- `TransactionPostCommitException`: Physical commit succeeded durably, but an `AfterCommitAsync` hook failed.

### 5. Remarks
Always consume `ITransaction` inside `await using`. Disposing without calling `CommitAsync` automatically rolls back uncommitted changes.

### 6. Basic Example
```csharp
using System.Threading;
using System.Threading.Tasks;
using EricksonLopez.Transaction;
using EricksonLopez.Transaction.Dapper;

public static async Task ManualCommitAsync(ITransactionManager manager, CancellationToken ct)
{
    await using ITransaction tx = await manager.BeginAsync(TransactionOptions.Default, ct);
    await tx.Context.ExecuteAsync("INSERT INTO audit (msg) VALUES ('manual');", cancellationToken: ct);
    await tx.CommitAsync(ct);
}
```

### 7. Advanced Example
```csharp
using System.Threading;
using System.Threading.Tasks;
using EricksonLopez.Transaction;

public static async Task ManualSavepointOnTransactionAsync(ITransactionManager manager, CancellationToken ct)
{
    await using ITransaction tx = await manager.BeginAsync(TransactionOptions.Default, ct);
    ISavepoint sp = await tx.CreateSavepointAsync("sp_checkpoint", ct);
    await sp.RollbackAsync(ct);
    await tx.CommitAsync(ct);
}
```

### 8. Best Practices
- Always dispose `ITransaction` with `await using` to prevent leaked connections.

### 9. Performance Profile
Zero additional allocations on the fast commit path when no enlistments or savepoints are registered.

### 10. Common Errors
- Attempting to call `RollbackAsync` after catching `TransactionPostCommitException`; the physical database transaction is already committed.

### 11. When to Use
Use `BeginAsync` + `ITransaction` when controlling transaction boundaries across async streams or non-lambda control flows.

### 12. When NOT to Use
Prefer `ITransactionManager.ExecuteAsync` for standard scoped operations.

---

## `EricksonLopez.Transaction.IDeferredTransactionContext.EnsureMaterializedAsync`

### 1. Signature
```csharp
public interface IDeferredTransactionContext : ITransactionContext
{
    bool IsMaterialized { get; }
    DbConnection? ActiveConnection { get; }
    DbTransaction? ActiveTransaction { get; }

    ValueTask EnsureMaterializedAsync(CancellationToken cancellationToken = default);
}
```

### 2. Parameters
| Parameter | Type | Description | Invariants / Constraints | Default |
|---|---|---|---|---|
| `cancellationToken` | `CancellationToken` | Cancellation token used when opening the physical connection and beginning the transaction. | Must not be invoked on an already disposed context (throws `ObjectDisposedException`); idempotent under concurrent callers via `SemaphoreSlim`. | `default` |

### 3. Returns
Returns `ValueTask` completing immediately (`ValueTask.CompletedTask`) if already materialized, or asynchronously once physical connection, transaction, dialect read-only setup, and `ITransactionLifecycleInterceptor.OnTransactionOpenedAsync` complete.

### 4. Exceptions & Failure Contracts
- `ObjectDisposedException`: Context already disposed.
- `OperationCanceledException`: Canceled prior to or during connection checkout.
- Provider exceptions from `IDbConnectionFactory.CreateConnectionAsync` or `DbConnection.BeginTransactionAsync` (connection cleaned up before rethrowing).

### 5. Remarks
Protected by a `SemaphoreSlim` gate ensuring single-flight materialization while allowing reentrant SQL inside `ITransactionLifecycleInterceptor.OnTransactionOpenedAsync`. Accessing `IsMaterialized`, `ActiveConnection`, and `ActiveTransaction` never triggers materialization.

### 6. Basic Example
```csharp
using System.Threading;
using System.Threading.Tasks;
using EricksonLopez.Transaction;

public static async Task InspectDeferredAsync(ITransactionManager manager, CancellationToken ct)
{
    await manager.ExecuteAsync(async ctx =>
    {
        if (ctx is IDeferredTransactionContext deferred && !deferred.IsMaterialized)
        {
            await deferred.EnsureMaterializedAsync(ct);
        }
    }, TransactionOptions.Deferred, ct);
}
```

### 7. Advanced Example
```csharp
using System.Threading;
using System.Threading.Tasks;
using EricksonLopez.Transaction;
using EricksonLopez.Transaction.Dapper;

public static async Task PreFlightThenMaterializeAsync(ITransactionManager manager, CancellationToken ct)
{
    await manager.ExecuteAsync(async ctx =>
    {
        // Slow external check runs with zero DB connection checked out
        await Task.Delay(10, ct);
        // First Dapper call triggers materialization automatically
        await ctx.ExecuteAsync("INSERT INTO events (kind) VALUES ('verified');", cancellationToken: ct);
    }, TransactionOptions.Deferred, ct);
}
```

### 8. Best Practices
- Use `ActiveConnection` / `ActiveTransaction` for diagnostic inspection so lazy scopes do not accidentally open connections.

### 9. Performance Profile
Zero connection pool acquisition if a deferred transaction exits early without SQL execution; fast-path `ValueTask.CompletedTask` once materialized.

### 10. Common Errors
- Accessing `ITransactionContext.Connection` while deferred triggers synchronous/blocking materialization or throws if async-only; prefer `EnsureMaterializedAsync` or `TransactionDapperExtensions`.

### 11. When to Use
Use with `TransactionOptions.Deferred` (`DeferAcquisition = true`) for Argon2id, OAuth/HTTP pre-flight, or conditional DB handlers.

### 12. When NOT to Use
Do not defer when SQL execution is unconditional and immediate connection failure fast-fail is desired.

---

## `EricksonLopez.Transaction.IDeferredTransactionUnitOfWork.EnsureTransactionAsync`

### 1. Signature
```csharp
public interface IDeferredTransactionUnitOfWork
{
    bool HasMaterializedTransaction { get; }
    ITransactionContext? CurrentContext { get; }

    ValueTask<ITransactionContext> EnsureTransactionAsync(CancellationToken cancellationToken = default);
    Task<ITransaction> BeginExplicitTransactionAsync(
        TransactionOptions? options = null,
        CancellationToken cancellationToken = default);
}
```

### 2. Parameters
| Parameter | Type | Description | Invariants / Constraints | Default |
|---|---|---|---|---|
| `cancellationToken` | `CancellationToken` | Cooperative cancellation token for deferred materialization or transaction start. | Must not be called after `DeferredTransactionUnitOfWork` disposal (throws `ObjectDisposedException`). | `default` |

### 3. Returns
`EnsureTransactionAsync` returns `ValueTask<ITransactionContext>` holding the materialized ambient context or a newly created scope-owned context. `BeginExplicitTransactionAsync` returns `Task<ITransaction>`.

### 4. Exceptions & Failure Contracts
- `ObjectDisposedException`: Thrown if `DeferredTransactionUnitOfWork` has already been disposed.

### 5. Remarks
Implemented by `DeferredTransactionUnitOfWork` (`IAsyncDisposable`, `IDisposable`), which also exposes `OwnedTransaction` and `CommitOwnedTransactionAsync`. Registered automatically as a scoped service by `AddTransaction` and all dialect `Add*Transaction` methods.

### 6. Basic Example
```csharp
using System.Threading;
using System.Threading.Tasks;
using EricksonLopez.Transaction;
using EricksonLopez.Transaction.Dapper;

public static async Task UseDeferredUnitOfWorkAsync(IDeferredTransactionUnitOfWork uow, CancellationToken ct)
{
    ITransactionContext ctx = await uow.EnsureTransactionAsync(ct);
    await ctx.ExecuteAsync("UPDATE items SET processed = 1;", cancellationToken: ct);
}
```

### 7. Advanced Example
```csharp
using System.Threading;
using System.Threading.Tasks;
using EricksonLopez.Transaction;
using EricksonLopez.Transaction.Dapper;

public static async Task ExplicitAfterPreFlightAsync(IDeferredTransactionUnitOfWork uow, CancellationToken ct)
{
    await Task.Delay(10, ct); // External HTTP call before DB checkout
    await using ITransaction tx = await uow.BeginExplicitTransactionAsync(TransactionOptions.Default, ct);
    await tx.Context.ExecuteAsync("INSERT INTO logins (ok) VALUES (1);", cancellationToken: ct);
    await tx.CommitAsync(ct);
}
```

### 8. Best Practices
- Use `BeginExplicitTransactionAsync` inside `INonAutoTransactionalCommand` handlers after external I/O or KDF hashing completes.

### 9. Performance Profile
Fast-path `ValueTask` check when ambient context is already materialized; `SemaphoreSlim` gate protects single-writer scope-owned creation.

### 10. Common Errors
- Calling `EnsureTransactionAsync` without a pre-existing outer scope and forgetting to call `DeferredTransactionUnitOfWork.CommitOwnedTransactionAsync` (or disposing without commit) rolls back the scope-owned transaction.

### 11. When to Use
Use when Application handlers need clean unit-of-work coordination over deferred or manual transaction boundaries.

### 12. When NOT to Use
Do not use when `ITransactionManager.ExecuteAsync` already wraps the entire handler cleanly.

---

## `EricksonLopez.Transaction.IAutonomousTransactionRunner.ExecuteAsync`

### 1. Signature
```csharp
public interface IAutonomousTransactionRunner
{
    Task ExecuteAsync(
        Func<CancellationToken, Task> operation,
        TransactionOptions? options = null,
        CancellationToken cancellationToken = default);

    Task ExecuteAsync(
        Func<ITransactionContext, CancellationToken, Task> operation,
        TransactionOptions? options = null,
        CancellationToken cancellationToken = default);

    Task<TResult> ExecuteAsync<TResult>(
        Func<CancellationToken, Task<TResult>> operation,
        TransactionOptions? options = null,
        CancellationToken cancellationToken = default);

    Task<TResult> ExecuteAsync<TResult>(
        Func<ITransactionContext, CancellationToken, Task<TResult>> operation,
        TransactionOptions? options = null,
        CancellationToken cancellationToken = default);
}
```

### 2. Parameters
| Parameter | Type | Description | Invariants / Constraints | Default |
|---|---|---|---|---|
| `operation` | `Func<..., Task>` / `Func<..., Task<TResult>>` | Asynchronous delegate executed on an isolated `RequireNew` connection. | Must not be `null` (throws `ArgumentNullException`); runs independently of any ambient outer transaction. | None (Required) |
| `options` | `TransactionOptions?` | Optional configuration overrides for the autonomous transaction. | `NestedBehavior = RequireNew`, `OwnsConnection = true`, and `DeferAcquisition = false` are forced internally; non-null `Timeout` must be `> TimeSpan.Zero`. | `null` |
| `cancellationToken` | `CancellationToken` | Cooperative cancellation token merged with `options.Timeout`. | Checked prior to execution and commit. | `default` |

### 3. Returns
`Task` or `Task<TResult>` resolving after the independent physical transaction commits durably.

### 4. Exceptions & Failure Contracts
- `ArgumentNullException`: `operation` is `null`.
- `ArgumentOutOfRangeException`: `options.Timeout <= TimeSpan.Zero`.
- `TransactionTimeoutException`: Configured timeout elapsed prior to caller cancellation.

### 5. Remarks
Implemented by `AutonomousTransactionRunner` (production) and `FakeAutonomousTransactionRunner` (unit tests). Commits survive even if an enclosing outer ambient transaction rolls back.

### 6. Basic Example
```csharp
using System.Threading;
using System.Threading.Tasks;
using EricksonLopez.Transaction;
using EricksonLopez.Transaction.Dapper;

public static Task RecordAuditAsync(IAutonomousTransactionRunner runner, string userId, CancellationToken ct) =>
    runner.ExecuteAsync(
        async (ctx, token) => await ctx.ExecuteAsync(
            "INSERT INTO audit_events (user_id) VALUES (@userId);",
            new { userId },
            cancellationToken: token),
        TransactionOptions.Autonomous,
        ct);
```

### 7. Advanced Example
```csharp
using System;
using System.Threading;
using System.Threading.Tasks;
using EricksonLopez.Transaction;
using EricksonLopez.Transaction.Dapper;

public static async Task<int> RecordLockoutSurvivingRollbackAsync(
    ITransactionManager manager,
    IAutonomousTransactionRunner runner,
    string userId,
    CancellationToken ct)
{
    int attempts = 0;
    try
    {
        await manager.ExecuteAsync(async _ =>
        {
            attempts = await runner.ExecuteAsync(
                async (auditCtx, token) => await auditCtx.ExecuteScalarAsync<int>(
                    "INSERT INTO lockouts (user_id) VALUES (@userId); SELECT 1;",
                    new { userId },
                    cancellationToken: token),
                TransactionOptions.WithTimeout(TimeSpan.FromSeconds(5)),
                ct);
            throw new InvalidOperationException("Outer business failure");
        }, TransactionOptions.Default, ct);
    }
    catch (InvalidOperationException)
    {
        // Autonomous lockout commit remains persisted
    }

    return attempts;
}
```

### 8. Best Practices
- Size the database pool `MaxPoolSize` above peak concurrent outer + autonomous pairs to avoid connection pool starvation.

### 9. Performance Profile
Opens one independent pooled connection per invocation; zero reflection overhead.

### 10. Common Errors
- Using shared-cache in-memory SQLite concurrently with an active outer write lock causes SQLite `SQLITE_BUSY`; use separate databases or PostgreSQL/SQL Server for concurrent writers.

### 11. When to Use
Use for security audit logs, authentication lockout counters, and compromised refresh-token revocation that must persist regardless of outer rollback.

### 12. When NOT to Use
Do not use for domain writes that must roll back atomically with the parent business transaction.

---

## `EricksonLopez.Transaction.ITransactionLifecycleInterceptor.OnTransactionOpenedAsync`

### 1. Signature
```csharp
public interface ITransactionLifecycleInterceptor
{
    Task OnTransactionOpenedAsync(
        ITransactionContext context,
        CancellationToken cancellationToken = default);
}
```

### 2. Parameters
| Parameter | Type | Description | Invariants / Constraints | Default |
|---|---|---|---|---|
| `context` | `ITransactionContext` | Newly opened physical transaction context passed to the interceptor. | Connection and transaction are guaranteed materialized and open before invocation; reentrant `ITransactionContext` SQL calls are supported. | None (Required) |
| `cancellationToken` | `CancellationToken` | Cooperative cancellation token for session initialization SQL (e.g., RLS claims). | Throwing or canceling aborts initialization, rolls back/cleans up connection and transaction, and propagates the exception. | `default` |

### 3. Returns
Returns `Task` completing before any user SQL statements execute on the physical transaction.

### 4. Exceptions & Failure Contracts
Any exception thrown aborts transaction initialization, rolls back/cleans up the connection and transaction, and propagates to the caller.

### 5. Remarks
Invoked on both eager `BeginAsync` and deferred `EnsureMaterializedAsync` physical opens. Reentrant SQL via `TransactionDapperExtensions` inside `OnTransactionOpenedAsync` is safe and does not deadlock.

### 6. Basic Example
```csharp
using System.Threading;
using System.Threading.Tasks;
using EricksonLopez.Transaction;
using EricksonLopez.Transaction.Dapper;

public sealed class RlsTenantInterceptor(string tenantId) : ITransactionLifecycleInterceptor
{
    public Task OnTransactionOpenedAsync(ITransactionContext context, CancellationToken cancellationToken = default) =>
        context.ExecuteAsync(
            "SELECT set_config('app.tenant_id', @tenantId, true);",
            new { tenantId },
            cancellationToken: cancellationToken);
}
```

### 7. Advanced Example
```csharp
using System.Collections.Generic;
using EricksonLopez.Transaction;

public static TransactionManager CreateTenantAwareManager(
    IDbConnectionFactory factory,
    IEnumerable<ITransactionLifecycleInterceptor> interceptors) =>
    new TransactionManager(factory, logger: null, dialects: null, lifecycleInterceptors: interceptors);
```

### 8. Best Practices
- Keep session initialization SQL idempotent and local to the transaction (`set_config(..., true)` in PostgreSQL).

### 9. Performance Profile
Invoked once per physical transaction open; skipped entirely when deferred transactions never execute SQL.

### 10. Common Errors
- Calling `DbConnection.Close()` inside the interceptor triggers compile-time Roslyn error `ELT001`.

### 11. When to Use
Use for multi-tenant Row-Level Security (RLS) session variables or audit session correlation headers.

### 12. When NOT to Use
Do not use for commit/rollback hooks; implement `ITransactionEnlistment` instead.

---

## `EricksonLopez.Transaction.Result.TransactionResultExtensions.ExecuteResultAsync`

### 1. Signature
```csharp
public static class TransactionResultExtensions
{
    public static Task<EricksonLopez.Result.Result> ExecuteResultAsync(
        this ITransactionManager manager,
        Func<ITransactionContext, Task<EricksonLopez.Result.Result>> operation,
        TransactionOptions? options = null,
        CancellationToken cancellationToken = default);

    public static Task<Result<TValue>> ExecuteResultAsync<TValue>(
        this ITransactionManager manager,
        Func<ITransactionContext, Task<Result<TValue>>> operation,
        TransactionOptions? options = null,
        CancellationToken cancellationToken = default);

    public static Task<EricksonLopez.Result.Result> ExecuteResultAsync(
        this ITransactionManager manager,
        Func<Task<EricksonLopez.Result.Result>> operation,
        TransactionOptions? options = null,
        CancellationToken cancellationToken = default);

    public static Task<Result<TValue>> ExecuteResultAsync<TValue>(
        this ITransactionManager manager,
        Func<Task<Result<TValue>>> operation,
        TransactionOptions? options = null,
        CancellationToken cancellationToken = default);
}
```

### 2. Parameters
| Parameter | Type | Description | Invariants / Constraints | Default |
|---|---|---|---|---|
| `manager` | `ITransactionManager` | Transaction coordinator instance orchestrating the unit of work. | Must not be `null` (throws `ArgumentNullException`). | None (Required) |
| `operation` | `Func<..., Task<Result>>` / `Func<..., Task<Result<TValue>>>` | Delegate returning a functional `EricksonLopez.Result` outcome. | Must not be `null` (throws `ArgumentNullException`); context-receiving overloads reject `NestedTransactionBehavior.Suppress` with `InvalidOperationException`. | None (Required) |
| `options` | `TransactionOptions?` | Transaction configuration governing commit-on-failure, isolation, deferral, and nesting. | When non-null, `Timeout` must be `> TimeSpan.Zero`; `ITransactionContext.IsRollbackOnly` always overrides `CommitOnFailure`. | `null` |
| `cancellationToken` | `CancellationToken` | Cooperative cancellation token enforced prior to commit. | Merged with `options.Timeout`. | `default` |

### 3. Returns
Returns `Task<Result>` or `Task<Result<TValue>>` preserving the domain outcome after committing success (or `CommitOnFailure` when not rollback-only) or rolling back failure.

### 4. Exceptions & Failure Contracts
- Expected domain/validation failures return `Result.Failure(Error)` without throwing exceptions.
- Guard exceptions: `ArgumentNullException`, `ArgumentOutOfRangeException`, `InvalidOperationException` (context overload with `Suppress`), `TransactionTimeoutException`.

### 5. Remarks
Supports `NestedTransactionBehavior.Suppress` on parameterless overloads and respects `ITransactionContext.IsRollbackOnly` even when `TransactionOptions.CommitOnFailure` is `true`.

### 6. Basic Example
```csharp
using System.Threading;
using System.Threading.Tasks;
using EricksonLopez.Result;
using EricksonLopez.Transaction;
using EricksonLopez.Transaction.Result;

public static Task<EricksonLopez.Result.Result> ValidateAndSaveAsync(ITransactionManager manager, bool valid, CancellationToken ct) =>
    manager.ExecuteResultAsync(
        async _ => valid
            ? EricksonLopez.Result.Result.Success()
            : EricksonLopez.Result.Result.Failure(Error.Validation("INVALID", "Validation failed.")),
        TransactionOptions.Default,
        ct);
```

### 7. Advanced Example
```csharp
using System.Threading;
using System.Threading.Tasks;
using EricksonLopez.Result;
using EricksonLopez.Transaction;
using EricksonLopez.Transaction.Result;

public static Task<Result<string>> CommitAuditOnFailureAsync(ITransactionManager manager, CancellationToken ct) =>
    manager.ExecuteResultAsync(
        async _ =>
        {
            await Task.Yield();
            return Result<string>.Failure(Error.Conflict("LOCKOUT", "Lockout counter persisted."));
        },
        new TransactionOptions { CommitOnFailure = true },
        ct);
```

### 8. Best Practices
- Always prefer `ExecuteResultAsync` over `ExecuteAsync` when delegates return `Result` or `Result<TValue>`.

### 9. Performance Profile
Zero reflection overhead; inspects `IResultOutcome.IsSuccess` directly via interface constraint.

### 10. Common Errors
- Using `ITransactionManager.ExecuteAsync` with a `Result`-returning delegate commits even when `IsFailure` is `true`.

### 11. When to Use
Use for all Railway-Oriented Programming application services and handlers returning `EricksonLopez.Result`.

### 12. When NOT to Use
Do not use when inside `TransactionPipelineBehavior` (which already inspects `IResultOutcome` automatically).

---

## `EricksonLopez.Transaction.Dapper.TransactionDapperExtensions.AsCommand`

### 1. Signature
```csharp
public static class TransactionDapperExtensions
{
    public static CommandDefinition AsCommand(
        this ITransactionContext context,
        string commandText,
        object? parameters = null,
        CommandType? commandType = null,
        CommandFlags flags = CommandFlags.Buffered,
        int? commandTimeout = null,
        CancellationToken cancellationToken = default);
}
```

### 2. Parameters
| Parameter | Type | Description | Invariants / Constraints | Default |
|---|---|---|---|---|
| `context` | `ITransactionContext` | Active (or deferred) transaction context whose physical connection and transaction execute the command. | Must not be `null` (throws `ArgumentNullException`); sibling execution extensions materialize `IDeferredTransactionContext` first. | None (Required) |
| `commandText` | `string` | SQL text or stored procedure name to execute. | Must not be `null`, empty, or whitespace (throws `ArgumentException` / `ArgumentNullException`). | None (Required) |
| `parameters` | `object?` | Parameter object or `DynamicParameters` bound to the command. | Must match provider parameter placeholders when non-null. | `null` |
| `commandType` | `CommandType?` | Optional ADO.NET command interpretation (`Text`, `StoredProcedure`, `TableDirect`). | Inherits provider default when `null`. | `null` |
| `flags` | `CommandFlags` | Dapper execution flags controlling buffering and pipelining. | Unbuffered queries hold an open reader until consumed or disposed. | `CommandFlags.Buffered` |
| `commandTimeout` | `int?` | Per-command timeout in seconds. | When specified, must be non-negative per ADO.NET `IDbCommand.CommandTimeout` rules. | `null` |
| `cancellationToken` | `CancellationToken` | Command cancellation token merged with `context.CancellationToken`. | Disposed via enlisted `DisposableTokenEnlistment` (or `LinkedTokenDataReader` for streaming readers). | `default` |

### 3. Returns
Returns a `Dapper.CommandDefinition` bound to `context.Transaction` and the linked `CancellationToken`. Sibling methods (`ExecuteAsync`, `QueryAsync<T>`, `QuerySingleOrDefaultAsync<T>`, `QueryFirstOrDefaultAsync<T>`, `QuerySingleAsync<T>`, `QueryFirstAsync<T>`, `ExecuteScalarAsync<T>`, `QueryMultipleAsync`, `ExecuteReaderAsync`) also automatically materialize `IDeferredTransactionContext` before executing.

### 4. Exceptions & Failure Contracts
- `ArgumentNullException`: `context` is `null`.
- `ArgumentException`: `commandText` is null or whitespace.

### 5. Remarks
Prevents `CancellationTokenSource` leaks by enlisting `DisposableTokenEnlistment` on `context` or wrapping returned `IDataReader` in `LinkedTokenDataReader`.

### 6. Basic Example
```csharp
using System.Threading;
using System.Threading.Tasks;
using Dapper;
using EricksonLopez.Transaction;
using EricksonLopez.Transaction.Dapper;

public static Task<int> InsertItemAsync(ITransactionContext context, string id, CancellationToken ct) =>
    context.Connection.ExecuteAsync(
        context.AsCommand("INSERT INTO items (id) VALUES (@id);", new { id }, cancellationToken: ct));
```

### 7. Advanced Example
```csharp
using System.Data;
using System.Threading;
using System.Threading.Tasks;
using EricksonLopez.Transaction;
using EricksonLopez.Transaction.Dapper;

public static async Task<int> ExecuteAndReadScalarAsync(ITransactionContext context, CancellationToken ct)
{
    await context.ExecuteAsync("INSERT INTO items (id) VALUES ('a');", cancellationToken: ct);
    return await context.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM items;", cancellationToken: ct);
}
```

### 8. Best Practices
- Prefer `context.ExecuteAsync(...)` / `context.QueryAsync<T>(...)` directly when you do not need custom `CommandFlags`, as they automatically materialize deferred transactions.

### 9. Performance Profile
Zero extra CTS allocations when caller token equals `context.CancellationToken` or is non-cancelable.

### 10. Common Errors
- Disposing `IDataReader` from `ExecuteReaderAsync` prematurely is required to release linked tokens; wrap in `using`.

### 11. When to Use
Use whenever executing parameterized SQL via Dapper inside an `ITransactionContext`.

### 12. When NOT to Use
Do not use when entity change tracking via Entity Framework Core is required; use `DbContextTransactionExtensions.UseTransactionAsync`.

---

## `EricksonLopez.Transaction.EntityFrameworkCore.DbContextTransactionExtensions.UseTransactionAsync`

### 1. Signature
```csharp
public static class DbContextTransactionExtensions
{
    public static Task UseTransactionAsync(
        this DbContext dbContext,
        ITransactionContext transactionContext,
        CancellationToken cancellationToken = default);
}
```

### 2. Parameters
| Parameter | Type | Description | Invariants / Constraints | Default |
|---|---|---|---|---|
| `dbContext` | `DbContext` | EF Core `DbContext` instance to enlist into the active transaction. | Must not be `null` (throws `ArgumentNullException`); must not already hold a different open `DbConnection` (throws `InvalidOperationException`). | None (Required) |
| `transactionContext` | `ITransactionContext` | Active or deferred transaction context owning the physical connection and `DbTransaction`. | Must not be `null` (throws `ArgumentNullException`); attached with `contextOwnsConnection: false`. | None (Required) |
| `cancellationToken` | `CancellationToken` | Cooperative cancellation token checked while materializing deferred contexts and binding EF Core. | Propagates `OperationCanceledException` if canceled prior to completion. | `default` |

### 3. Returns
Returns `Task` completing once any deferred context is materialized, the `DbConnection` is shared, and `dbContext.Database.UseTransactionAsync` completes.

### 4. Exceptions & Failure Contracts
- `ArgumentNullException`: `dbContext` or `transactionContext` is `null`.
- `InvalidOperationException`: `dbContext` is already bound to a different open `DbConnection` instance.

### 5. Remarks
Sets `contextOwnsConnection: false` when attaching `transactionContext.Connection` so `TransactionManager` retains ownership of connection disposal.

### 6. Basic Example
```csharp
using System.Threading;
using System.Threading.Tasks;
using EricksonLopez.Transaction;
using EricksonLopez.Transaction.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;

public static async Task SaveEfEntitiesAsync(DbContext dbContext, ITransactionContext context, CancellationToken ct)
{
    await dbContext.UseTransactionAsync(context, ct);
    await dbContext.SaveChangesAsync(ct);
}
```

### 7. Advanced Example
```csharp
using System.Threading;
using System.Threading.Tasks;
using EricksonLopez.Transaction;
using EricksonLopez.Transaction.Dapper;
using EricksonLopez.Transaction.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;

public static Task RunHybridAsync(ITransactionManager manager, DbContext dbContext, CancellationToken ct) =>
    manager.ExecuteAsync(async context =>
    {
        await dbContext.UseTransactionAsync(context, context.CancellationToken);
        await dbContext.SaveChangesAsync(context.CancellationToken);
        await context.ExecuteAsync("UPDATE stats SET count = count + 1;", cancellationToken: context.CancellationToken);
    }, TransactionOptions.Default, ct);
```

### 8. Best Practices
- Call `UseTransactionAsync` before issuing EF Core queries or `SaveChangesAsync`.

### 9. Performance Profile
Zero connection overhead; shares the existing physical `DbConnection` and `DbTransaction`.

### 10. Common Errors
- Calling `dbContext.Database.BeginTransactionAsync()` inside `ExecuteAsync` fails because a transaction is already active.

### 11. When to Use
Use when combining EF Core domain persistence and Dapper queries in a single atomic transaction.

### 12. When NOT to Use
Do not use when `DbContext` is not relational or manages an isolated read-only context outside transactions.

---

## `EricksonLopez.Transaction.Mediator.TransactionPipelineBehavior<TRequest, TResponse>.Handle`

### 1. Signature
```csharp
public sealed class TransactionPipelineBehavior<TRequest, TResponse> : IPipelineBehavior<TRequest, TResponse>
    where TRequest : notnull
{
    public TransactionPipelineBehavior(
        ITransactionManager transactionManager,
        IEnumerable<ITransactionEnlistment>? enlistments = null);

    [ActivatorUtilitiesConstructor]
    public TransactionPipelineBehavior(
        ITransactionManager transactionManager,
        IEnumerable<ITransactionEnlistment>? enlistments,
        TransactionPipelineOptions? pipelineOptions);

    public static bool IsTransactionalRequest(TRequest request);

    public ValueTask<TResponse> Handle<TNext>(
        TRequest request,
        TNext next,
        CancellationToken cancellationToken)
        where TNext : struct, INext<TResponse>;
}
```

### 2. Parameters
| Parameter | Type | Description | Invariants / Constraints | Default |
|---|---|---|---|---|
| `request` | `TRequest` | Mediator request dispatched through the pipeline. | Evaluated via zero-reflection `IsTransactionalRequest(request)` marker checks (`ITransactionalCommandOptions`, `IDeferredTransactionalCommand`, `INonTransactionalCommand`, etc.). | None (Required) |
| `next` | `TNext` | Struct continuation (`where TNext : struct, INext<TResponse>`) invoking downstream behaviors and the handler. | Constrained to value-type continuations for zero delegate allocation on hot path. | None (Required) |
| `cancellationToken` | `CancellationToken` | Cooperative cancellation token merged with resolved `TransactionOptions.Timeout`. | Checked prior to commit; triggers rollback if canceled during execution. | None (Required) |

### 3. Returns
Returns `ValueTask<TResponse>` with the handler response after automatic commit or rollback.

### 4. Exceptions & Failure Contracts
- `ArgumentOutOfRangeException`: Invalid `TransactionOptions.Timeout`.
- `TransactionTimeoutException`: Execution exceeded configured timeout.
- `AggregateException`: Thrown if handler fails and rollback itself throws.
- Functional `IResultOutcome` failures trigger rollback unless `ICommitOnFailureCommand`, `TransactionOptions.CommitOnFailure`, or `IConditionalCommitCommand<TResponse>.ShouldCommit` returns `true` (and `IsRollbackOnly` is `false`).

### 5. Remarks
Zero reflection (`ADR-032`). Inspects `ITransactionalCommandOptions`, `IDeferredTransactionalCommand`, `INonTransactionalCommand`, `INonAutoTransactionalCommand`, `ICommitOnFailureCommand`, and `IConditionalCommitCommand<TResponse>`. `[TransactionalAttribute]` is metadata-only.

### 6. Basic Example
```csharp
using EricksonLopez.Mediator;
using EricksonLopez.Result;
using EricksonLopez.Transaction.Mediator;
using Microsoft.Extensions.DependencyInjection;

public sealed record CreateCustomerCommand(string Name) : ICommand<Result<string>>, ITransactionalCommand;

public static void Register(IServiceCollection services) =>
    services.AddTransactionPipelineBehavior();
```

### 7. Advanced Example
```csharp
using System;
using EricksonLopez.Mediator;
using EricksonLopez.Result;
using EricksonLopez.Transaction;
using EricksonLopez.Transaction.Mediator;

public sealed record RevokeOrValidateCommand(bool TheftDetected)
    : ICommand<Result<string>>, ITransactionalCommandOptions, IDeferredTransactionalCommand, IConditionalCommitCommand<Result<string>>
{
    public TransactionOptions TransactionOptions => TransactionOptions.WithTimeout(TimeSpan.FromSeconds(10));
    public bool ShouldCommit(Result<string> response) => TheftDetected && response.IsFailure;
}
```

### 8. Best Practices
- Register with `AddTransactionPipelineBehavior(o => o.DeferAcquisitionByDefault = true)` when commands frequently perform pre-DB validation.

### 9. Performance Profile
Struct `TNext` continuation and zero-reflection interface checks keep dispatch allocations minimal and 100% Native AOT compatible.

### 10. Common Errors
- Expecting `[Transactional(IsolationLevel.Serializable)]` alone to change runtime isolation; implement `ITransactionalCommandOptions` instead.

### 11. When to Use
Use for declarative transaction management across CQRS mediator command pipelines.

### 12. When NOT to Use
Implement `INonAutoTransactionalCommand` when handlers perform long external HTTP/KDF calls before calling `IDeferredTransactionUnitOfWork.BeginExplicitTransactionAsync`.

---

## `EricksonLopez.Transaction.Resilience.PollyTransactionExtensions.HandleAmbiguousCommit`

### 1. Signature
```csharp
public static class PollyTransactionExtensions
{
    public static PolicyBuilder HandleAmbiguousCommit(this PolicyBuilder policyBuilder);
    public static PolicyBuilder HandleAmbiguousCommit();
    public static PredicateBuilder<object> HandleAmbiguousCommit(this PredicateBuilder predicateBuilder);
    public static PredicateBuilder<TResult> HandleAmbiguousCommit<TResult>(this PredicateBuilder<TResult> predicateBuilder);
}
```

### 2. Parameters
| Parameter | Type | Description | Invariants / Constraints | Default |
|---|---|---|---|---|
| `policyBuilder` / `predicateBuilder` | `PolicyBuilder` / `PredicateBuilder` / `PredicateBuilder<TResult>` | Polly v7 or v8 exception predicate builder to configure (parameterless overload instantiates a new `PolicyBuilder`). | Extension receiver parameter must not be `null` (throws `ArgumentNullException`). | None (`PolicyBuilder` optional on v7 parameterless overload) |

### 3. Returns
Returns configured `PolicyBuilder`, `PredicateBuilder<object>`, or `PredicateBuilder<TResult>` matching `TransactionCommitException` where `IsAmbiguous == true`.

### 4. Exceptions & Failure Contracts
- `ArgumentNullException`: Builder argument is `null`.

### 5. Remarks
Never attach blind retries to ambiguous commits unless the operation is guarded by an idempotency key or reconciliation check.

### 6. Basic Example
```csharp
using EricksonLopez.Transaction.Resilience;
using Polly;

ResiliencePipeline pipeline = new ResiliencePipelineBuilder()
    .AddRetry(new Polly.Retry.RetryStrategyOptions
    {
        ShouldHandle = new PredicateBuilder().HandleAmbiguousCommit(),
        MaxRetryAttempts = 2
    })
    .Build();
```

### 7. Advanced Example
```csharp
using EricksonLopez.Transaction.Resilience;
using Polly;

ResiliencePipeline<string> typedPipeline = new ResiliencePipelineBuilder<string>()
    .AddRetry(new Polly.Retry.RetryStrategyOptions<string>
    {
        ShouldHandle = new PredicateBuilder<string>().HandleAmbiguousCommit(),
        MaxRetryAttempts = 2
    })
    .Build();
```

### 8. Best Practices
- Pair `HandleAmbiguousCommit` with idempotent reconciliation queries or persisted idempotency keys.

### 9. Performance Profile
Zero-allocation static predicate lambda (`static ex => ex.IsAmbiguous`).

### 10. Common Errors
- Retrying non-idempotent operations on ambiguous commits causes duplicate side effects.

### 11. When to Use
Use when configuring outer Polly v7/v8 resilience pipelines for idempotent transactional commands.

### 12. When NOT to Use
Do not use without an idempotency verification mechanism.

---

## `EricksonLopez.Transaction.PostgreSql.PostgreSqlErrorClassifier.IsTransient`

### 1. Signature
```csharp
public static class PostgreSqlErrorClassifier
{
    public const string SerializationFailureSqlState = "40001";
    public const string DeadlockDetectedSqlState = "40P01";
    public const string InFailedSqlTransactionSqlState = "25P02";
    public const string LockNotAvailableSqlState = "55P03";
    public const string TooManyConnectionsSqlState = "53300";
    public const string QueryCanceledSqlState = "57014";
    public const string AdminShutdownSqlState = "57P01";
    public const string CrashShutdownSqlState = "57P02";
    public const string CannotConnectNowSqlState = "57P03";
    public const string ConnectionFailureSqlState = "08006";

    public static bool IsSerializationFailure(Exception? exception);
    public static bool IsDeadlock(Exception? exception);
    public static bool IsInFailedTransaction(Exception? exception);
    public static bool IsTransient(Exception? exception);
}
```

### 2. Parameters
| Parameter | Type | Description | Invariants / Constraints | Default |
|---|---|---|---|---|
| `exception` | `Exception?` | Exception (or nested/aggregate exception graph) to classify. | Passing `null` safely returns `false`; `TransactionCommitException { IsAmbiguous: true }` and `TransactionPostCommitException` always return `false` across all exception chains. | None (Required; nullable) |

### 3. Returns
`true` when `exception` is a transient PostgreSQL failure (`40001`, `40P01`, `55P03`, `53300`, `57P01`–`57P03`, `08*`, `NpgsqlException.IsTransient`, or `TimeoutException`) and contains no `TransactionCommitException { IsAmbiguous: true }` or `TransactionPostCommitException`.

### 4. Exceptions & Failure Contracts
Never throws; safely handles `null` and `AggregateException` chains.

### 5. Remarks
Sibling dialect classifiers enforce the exact same ambiguous-commit and post-commit non-retry invariant while exposing engine-specific helper predicates:
- **Serialization + Deadlock (`IsSerializationFailure`, `IsDeadlock`, `IsTransient`)**: `PostgreSqlErrorClassifier` (also adds `IsInFailedTransaction`), `SqlServerErrorClassifier`, `OracleErrorClassifier`
- **Deadlock + Lock Wait Timeout (`IsDeadlock`, `IsLockWaitTimeout`, `IsTransient`)**: `MySqlErrorClassifier`, `MariaDbErrorClassifier` (no `IsSerializationFailure` method)
- **File/Table Lock (`IsBusyOrLocked`, `IsTransient`)**: `SqliteErrorClassifier` (no `IsSerializationFailure` or `IsDeadlock` method)

### 6. Basic Example
```csharp
using System;
using EricksonLopez.Transaction.PostgreSql;

bool shouldRetry = PostgreSqlErrorClassifier.IsTransient(new TimeoutException("Transient timeout"));
```

### 7. Advanced Example
```csharp
using EricksonLopez.Transaction.PostgreSql;
using Polly;
using Polly.Retry;

ResiliencePipeline retry = new ResiliencePipelineBuilder()
    .AddRetry(new RetryStrategyOptions
    {
        ShouldHandle = new PredicateBuilder().Handle<Exception>(PostgreSqlErrorClassifier.IsTransient),
        MaxRetryAttempts = 3
    })
    .Build();
```

### 8. Best Practices
- Always wrap the outer `ITransactionManager.ExecuteAsync` call with the retry policy (`ADR-011`).

### 9. Performance Profile
Fast iterative/recursive type checks with zero heap allocations.

### 10. Common Errors
- Retrying inside an aborted PostgreSQL transaction block fails with `25P02` (`InFailedSqlTransactionSqlState`).

### 11. When to Use
Use as the retry predicate for outer Polly resilience policies targeting PostgreSQL, SQL Server, MySQL, MariaDB, Oracle, or SQLite.

### 12. When NOT to Use
Never retry inside an active transaction block or when `IsInFailedTransaction` is `true` without starting a fresh boundary.

---

## `EricksonLopez.Transaction.PostgreSql.PostgreSqlTransactionManager.BeginAsync`

### 1. Signature
```csharp
public sealed class PostgreSqlTransactionManager : ITransactionManager
{
    public PostgreSqlTransactionManager(
        IDbConnectionFactory connectionFactory,
        PostgreSqlTransactionOptions? options = null,
        ILogger<TransactionManager>? logger = null,
        IEnumerable<IDatabaseDialect>? dialects = null,
        IEnumerable<ITransactionLifecycleInterceptor>? lifecycleInterceptors = null);

    public ITransactionContext? CurrentContext { get; }

    public Task<ITransaction> BeginAsync(TransactionOptions? options = null, CancellationToken cancellationToken = default);
    public Task ExecuteAsync(Func<ITransactionContext, Task> operation, TransactionOptions? options = null, CancellationToken cancellationToken = default);
    public Task ExecuteAsync(Func<Task> operation, TransactionOptions? options = null, CancellationToken cancellationToken = default);
    public Task<TResult> ExecuteAsync<TResult>(Func<ITransactionContext, Task<TResult>> operation, TransactionOptions? options = null, CancellationToken cancellationToken = default);
    public Task<TResult> ExecuteAsync<TResult>(Func<Task<TResult>> operation, TransactionOptions? options = null, CancellationToken cancellationToken = default);
}
```

### 2. Parameters
| Parameter | Type | Description | Invariants / Constraints | Default |
|---|---|---|---|---|
| `options` | `TransactionOptions?` | Explicit per-call transaction options. | Non-null `Timeout` must be `> TimeSpan.Zero`; when `null`, uses `PostgreSqlTransactionOptions` (`DeferAcquisitionByDefault`, `DefaultIsolationLevel`, `DefaultTimeout`). | `null` |
| `cancellationToken` | `CancellationToken` | Cooperative cancellation token checked before and during connection checkout / transaction begin. | Propagates `OperationCanceledException` when canceled prior to configured timeout. | `default` |

### 3. Returns
Returns `Task<ITransaction>` (or `Task` / `Task<TResult>` for `ExecuteAsync`) governed by PostgreSQL defaults when `options` is `null`.

### 4. Exceptions & Failure Contracts
Inherits all guard and operational exception contracts of `TransactionManager`.

### 5. Remarks
Registered automatically by all 4 `PostgreSqlTransactionExtensions.AddPostgreSqlTransaction` overloads as both `PostgreSqlTransactionManager` and `ITransactionManager`.

### 6. Basic Example
```csharp
using Microsoft.Extensions.DependencyInjection;

public static void ConfigurePostgres(IServiceCollection services, string connectionString) =>
    services.AddPostgreSqlTransaction(connectionString, opts => opts.DeferAcquisitionByDefault = true);
```

### 7. Advanced Example
```csharp
using System;
using EricksonLopez.Transaction;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

public static void ConfigurePostgresDataSource(IServiceCollection services, NpgsqlDataSource dataSource) =>
    services.AddPostgreSqlTransaction(dataSource, opts =>
    {
        opts.DeferAcquisitionByDefault = true;
        opts.DefaultIsolationLevel = TransactionIsolationLevel.ReadCommitted;
        opts.DefaultTimeout = TimeSpan.FromSeconds(15);
    });
```

### 8. Best Practices
- Share a singleton `NpgsqlDataSource` across the application host and pass it to `AddPostgreSqlTransaction(dataSource, configure)`.

### 9. Performance Profile
Zero-allocation default `TransactionOptions` projection cached at construction time.

### 10. Common Errors
- Expecting `PostgreSqlTransactionOptions` to override explicit non-null `TransactionOptions` passed to `ExecuteAsync`; explicit call options take precedence.

### 11. When to Use
Use in PostgreSQL applications requiring global deferred acquisition or default isolation/timeout policies.

### 12. When NOT to Use
Use standard `AddSqliteTransaction`, `AddSqlServerTransaction`, `AddMySqlTransaction`, `AddMariaDbTransaction`, or `AddOracleTransaction` for non-PostgreSQL engines.

---

## `EricksonLopez.Transaction.Testing.FakeTransactionManager.BeginAsync`

### 1. Signature
```csharp
public sealed class FakeTransactionManager : ITransactionManager
{
    public IReadOnlyList<FakeTransaction> StartedTransactions { get; }
    public Exception? ExceptionToThrowOnCommit { get; set; }
    public ITransactionContext? CurrentContext { get; set; }

    public Task<ITransaction> BeginAsync(TransactionOptions? options = null, CancellationToken cancellationToken = default);
    public Task ExecuteAsync(Func<ITransactionContext, Task> operation, TransactionOptions? options = null, CancellationToken cancellationToken = default);
    public Task ExecuteAsync(Func<Task> operation, TransactionOptions? options = null, CancellationToken cancellationToken = default);
    public Task<TResult> ExecuteAsync<TResult>(Func<ITransactionContext, Task<TResult>> operation, TransactionOptions? options = null, CancellationToken cancellationToken = default);
    public Task<TResult> ExecuteAsync<TResult>(Func<Task<TResult>> operation, TransactionOptions? options = null, CancellationToken cancellationToken = default);
}
```

### 2. Parameters
| Parameter | Type | Description | Invariants / Constraints | Default |
|---|---|---|---|---|
| `options` | `TransactionOptions?` | Explicit in-memory transaction options governing isolation level, timeout, and `NestedTransactionBehavior.Suppress`. | Context-receiving `ExecuteAsync` throws `InvalidOperationException` when paired with `NestedTransactionBehavior.Suppress`. | `null` |
| `cancellationToken` | `CancellationToken` | Cooperative cancellation token for simulated asynchronous execution. | Merged with `options.Timeout`; throws `TransactionTimeoutException` when simulated timeout expires first. | `default` |

### 3. Returns
Returns `Task<ITransaction>` wrapping a `FakeTransaction` recorded in `StartedTransactions`.

### 4. Exceptions & Failure Contracts
Throws `TransactionTimeoutException` when `options.Timeout` expires, `InvalidOperationException` on context overload with `Suppress`, or `ExceptionToThrowOnCommit` during commit when configured.

### 5. Remarks
Pairs with `FakeTransaction`, `FakeTransactionContext` (which throws `NotSupportedException` on physical `Connection`/`Transaction`), and `FakeAutonomousTransactionRunner` (`AutonomousTransactions`).

### 6. Basic Example
```csharp
using System.Threading.Tasks;
using EricksonLopez.Transaction.Testing;

public static async Task VerifyCommitCountAsync()
{
    var fakeManager = new FakeTransactionManager();
    await fakeManager.ExecuteAsync(async _ => await Task.Yield());
    int commits = fakeManager.StartedTransactions[0].CommitCount;
}
```

### 7. Advanced Example
```csharp
using System.Threading.Tasks;
using EricksonLopez.Transaction.Testing;

public static async Task VerifyAutonomousDoubleAsync()
{
    var fakeManager = new FakeTransactionManager();
    var fakeRunner = new FakeAutonomousTransactionRunner(fakeManager);
    await fakeRunner.ExecuteAsync(async (_, ct) => await Task.Yield());
    int autonomousCount = fakeRunner.AutonomousTransactions.Count;
}
```

### 8. Best Practices
- Assert on `StartedTransactions`, `CommitCount`, `RollbackCount`, and `CreatedSavepoints` instead of mocking `ITransactionManager`.

### 9. Performance Profile
In-memory execution in microseconds with zero I/O or container startup latency.

### 10. Common Errors
- Accessing `FakeTransactionContext.Connection` or `Transaction`; these throw `NotSupportedException` intentionally.

### 11. When to Use
Use in fast unit tests of Application Services and Mediator handlers.

### 12. When NOT to Use
Do not use to validate real SQL syntax or database constraint errors; use real SQLite or Testcontainers integration tests instead.

---

## `EricksonLopez.Transaction.Analyzers.ConnectionManipulationAnalyzer.Initialize`

### 1. Signature
```csharp
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class ConnectionManipulationAnalyzer : DiagnosticAnalyzer
{
    public const string DiagnosticId = "ELT001";
    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics { get; }
    public override void Initialize(AnalysisContext context);
}
```

### 2. Parameters
| Parameter | Type | Description | Invariants / Constraints | Default |
|---|---|---|---|---|
| `context` | `AnalysisContext` | Roslyn compiler `AnalysisContext` provided by the compiler host. | Invoked once per compilation to enable concurrent execution, generated-code filtering, and syntax-node registration (`ELT001`). | None (Required) |

### 3. Returns
`void` — registers syntax node actions for invocations, `using` statements, and `using` local declarations at compile time.

### 4. Exceptions & Failure Contracts
Emits build error **`ELT001`** (`DiagnosticSeverity.Error`) whenever user code invokes `Open*`, `Close*`, `Dispose*`, `ChangeDatabase*`, `BeginTransaction*` on `ITransactionContext.Connection` / `IDeferredTransactionContext.ActiveConnection` or `Commit*`, `Rollback*`, `Dispose*` on `ITransactionContext.Transaction` / `IDeferredTransactionContext.ActiveTransaction` (including `?.`, local aliases, and `using` declarations).

### 5. Remarks
Ships as a `netstandard2.0` Roslyn analyzer under `analyzers/dotnet/cs`. Cannot be triggered intentionally in Showcase projects compiled with `-warnaserror` because `ELT001` has `Error` severity.

### 6. Basic Example
```csharp
using System.Threading;
using System.Threading.Tasks;
using EricksonLopez.Transaction;
using EricksonLopez.Transaction.Dapper;

public static Task SafeContextUsageAsync(ITransactionContext context, CancellationToken ct) =>
    // Compliant: delegates lifecycle entirely to TransactionManager
    context.ExecuteAsync("SELECT 1;", cancellationToken: ct);
```

### 7. Advanced Example
```xml
<ProjectReference Include="..\..\src\EricksonLopez.Transaction.Analyzers\EricksonLopez.Transaction.Analyzers.csproj"
                  OutputItemType="Analyzer"
                  ReferenceOutputAssembly="false" />
```

### 8. Best Practices
- Keep `EricksonLopez.Transaction.Analyzers` referenced in every consuming Application and Infrastructure assembly.

### 9. Performance Profile
Runs concurrently during Roslyn compilation with zero runtime overhead.

### 10. Common Errors
- Assigning `var conn = context.Connection; conn.Close();` still triggers `ELT001` via local-alias dataflow tracking.

### 11. When to Use
Always include in projects consuming `EricksonLopez.Transaction` to prevent accidental state-machine corruption.

### 12. When NOT to Use
Only suppress with `#pragma warning disable ELT001` if integrating a legacy component with audited connection ownership.

---

## Core Infrastructure, Exceptions & Diagnostics Types

### `EricksonLopez.Transaction.Exceptions.TransactionException` & `TransactionRollbackException`
- **`TransactionException : Exception`** (`EricksonLopez.Transaction.Abstractions`): Base exception for all transaction lifecycle failures (`TransactionCommitException`, `TransactionPostCommitException`, `TransactionRollbackException`, `TransactionStateException`, `TransactionTimeoutException`).
  - Constructors: `TransactionException()`, `TransactionException(string message)`, `TransactionException(string message, Exception innerException)`.
- **`TransactionRollbackException : TransactionException`** (`EricksonLopez.Transaction.Abstractions`): Thrown when explicit rollback or scope teardown fails.
  - Constructors: `TransactionRollbackException(string message)`, `TransactionRollbackException(string message, Exception innerException)`.

### `EricksonLopez.Transaction.DelegateDbConnectionFactory`
```csharp
public sealed class DelegateDbConnectionFactory : IDbConnectionFactory
{
    public DelegateDbConnectionFactory(Func<CancellationToken, ValueTask<DbConnection>> asyncFactory);
    public DelegateDbConnectionFactory(Func<DbConnection> syncFactory);

    public ValueTask<DbConnection> CreateConnectionAsync(CancellationToken cancellationToken = default);
    public DbConnection CreateConnection();
}
```
- **Contract**: Guards `null` constructor delegates with `ArgumentNullException`. When built with `syncFactory`, `CreateConnectionAsync` automatically opens non-open/broken connections before returning; when built with `asyncFactory`, synchronous `CreateConnection()` throws `NotSupportedException`.

### `Microsoft.Extensions.DependencyInjection.TransactionServiceCollectionExtensions`
```csharp
public static class TransactionServiceCollectionExtensions
{
    public static IServiceCollection AddTransaction<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors)] TConnectionFactory>(
        this IServiceCollection services)
        where TConnectionFactory : class, IDbConnectionFactory;

    public static IServiceCollection AddTransaction(
        this IServiceCollection services,
        Func<IServiceProvider, IDbConnectionFactory> factoryResolver);

    public static IServiceCollection AddTransaction(
        this IServiceCollection services,
        Func<IServiceProvider, CancellationToken, ValueTask<DbConnection>> connectionProvider);

    public static IServiceCollection AddTransaction(
        this IServiceCollection services,
        Func<IServiceProvider, DbConnection> connectionProvider);
}
```
- Registers `IDbConnectionFactory`, `ITransactionManager`, `IAutonomousTransactionRunner`, and `IDeferredTransactionUnitOfWork` using `TryAddScoped`.

### `EricksonLopez.Transaction.Diagnostics.TransactionDiagnostics`
```csharp
public static class TransactionDiagnostics
{
    public const string SourceName = "EricksonLopez.Transaction";
    public const string Version = "2.0.0";

    public static readonly ActivitySource ActivitySource;
    public static readonly Meter Meter;

    public static Activity? StartTransactionActivity(
        Guid transactionId,
        TransactionIsolationLevel isolationLevel,
        string? transactionName = null,
        bool sanitizeTelemetryMetadata = false);

    public static void RecordStarted(TransactionIsolationLevel isolationLevel);
    public static void RecordCommitted(TransactionIsolationLevel isolationLevel, double durationMs);
    public static void RecordRolledBack(TransactionIsolationLevel isolationLevel, double durationMs);
    public static void RecordFailed(TransactionIsolationLevel isolationLevel, double durationMs, string? errorType);
    public static void RecordSavepointCreated();
    public static void RecordSavepointRolledBack();
    public static void RecordSavepointReleased();
}
```
- Exports OpenTelemetry `ActivitySource` and `Meter` under `SourceName = "EricksonLopez.Transaction"` and instrumentation schema **`Version = "2.0.0"`** (`transactions.started`, `transactions.committed`, `transactions.rolled_back`, `transactions.failed`, `transactions.duration`, and `transactions.savepoints.*` counters).

### `EricksonLopez.Transaction.Mediator.TransactionMediatorServiceCollectionExtensions`
```csharp
public static class TransactionMediatorServiceCollectionExtensions
{
    public static IServiceCollection AddTransactionPipelineBehavior(this IServiceCollection services);
    public static IServiceCollection AddTransactionPipelineBehavior(
        this IServiceCollection services,
        Action<TransactionPipelineOptions> configure);
}
```
- Registers open-generic `IPipelineBehavior<,>` (`TransactionPipelineBehavior<,>`) as `Transient` (`TryAddEnumerable`), plus singleton `TransactionPipelineOptions` when configured.

---

## Database Provider Factories & DI Extensions

Every provider `IDbConnectionFactory` enforces the same connection-opening contract:
- **`CreateConnectionAsync(CancellationToken)`**: Returns an **already-open** `DbConnection` ready for immediate `BeginTransactionAsync` or command execution (disposing the connection on open failure).
- **`CreateConnection()`**: Returns a **closed** provider `DbConnection` (unopened) for caller-controlled opening.

| Provider Package | Connection Factory (`IDbConnectionFactory`) | Disposal Contract | DI Extension (`Microsoft.Extensions.DependencyInjection`) | Registered `IDbConnectionFactory` Lifetime |
|---|---|---|---|---|
| `EricksonLopez.Transaction.PostgreSql` | `PostgreSqlConnectionFactory` (`NpgsqlDataSource` or `string`) | `IAsyncDisposable`, `IDisposable` (disposes owned `NpgsqlDataSource` only) | `AddPostgreSqlTransaction` (4 overloads: `string` / `NpgsqlDataSource`, optional `Action<PostgreSqlTransactionOptions>?`) | **`Scoped`** (`NpgsqlDataSource` & `PostgreSqlTransactionOptions` are `Singleton`) |
| `EricksonLopez.Transaction.SqlServer` | `SqlServerConnectionFactory(string connectionString)` | None (`IDbConnectionFactory` only) | `AddSqlServerTransaction(string connectionString)` | `Singleton` |
| `EricksonLopez.Transaction.MySql` | `MySqlConnectionFactory(string connectionString)` | None (`IDbConnectionFactory` only) | `AddMySqlTransaction(string connectionString)` | `Singleton` |
| `EricksonLopez.Transaction.MariaDb` | `MariaDbConnectionFactory(string connectionString)` | None (`IDbConnectionFactory` only) | `AddMariaDbTransaction(string connectionString)` | `Singleton` |
| `EricksonLopez.Transaction.Oracle` | `OracleConnectionFactory(string connectionString)` | None (`IDbConnectionFactory` only) | `AddOracleTransaction(string connectionString)` | `Singleton` |
| `EricksonLopez.Transaction.Sqlite` | `SqliteConnectionFactory(string connectionString)` | None (`IDbConnectionFactory` only) | `AddSqliteTransaction(string connectionString)` | `Singleton` |

- All six `Add*Transaction` extensions register `ITransactionManager`, `IAutonomousTransactionRunner`, and `IDeferredTransactionUnitOfWork` as `Scoped`.
- `AddPostgreSqlTransaction` additionally registers `PostgreSqlTransactionOptions` (`Singleton`), `NpgsqlDataSource` (`Singleton`), `PostgreSqlTransactionManager` (`Scoped`), and `IDbConnectionFactory` -> `PostgreSqlConnectionFactory` (**`Scoped`**) wrapping the singleton `NpgsqlDataSource`.
- `PostgreSqlTransactionOptions` exposes `DeferAcquisitionByDefault` (`false`), `DefaultIsolationLevel` (`TransactionIsolationLevel.ReadCommitted`), and `DefaultTimeout` (`null`).
