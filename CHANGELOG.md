# Changelog

All notable changes to EricksonLopez.Transaction will be documented in this file.

The format is based on [Keep a Changelog](https://keepachangelog.com/en/1.1.0/),
and this project adheres to [Semantic Versioning](https://semver.org/spec/v2.0.0.html).

## [Unreleased]

## [3.0.0] - 2026-12-28
### Breaking Changes
- **BC-015: Pre-Commit Cancellation Enforcement in `ExecuteAsync` and `ExecuteResultAsync`**
  - **Component**: `TransactionManager` (`src/EricksonLopez.Transaction/TransactionManager.cs:253`), `TransactionResultExtensions` (`src/EricksonLopez.Transaction.Result/TransactionResultExtensions.cs:179`), `TransactionPipelineBehavior` (`src/EricksonLopez.Transaction.Mediator/TransactionPipelineBehavior.cs:169-179`), `FakeTransactionManager` (`src/EricksonLopez.Transaction.Testing/FakeTransactionManager.cs`)
  - **Previous State**: If user code signaled cancellation or swallowed `OperationCanceledException`, `TransactionManager.ExecuteAsync` and `ExecuteResultAsync` ignored cancellation and committed the transaction.
  - **Current State**: `combinedToken.ThrowIfCancellationRequested()` is enforced immediately before invoking `CommitAsync`, guaranteeing that canceled operations roll back and throw `OperationCanceledException` (or `TransactionTimeoutException` when the configured timeout elapsed).
  - **Impact**: Applications where operational delegates swallowed cancellation exceptions and expected partial transactions to commit now experience clean rollback and cancellation propagation.
  - **Migration**: Ensure transactional delegates propagate cancellation signals, and handle `OperationCanceledException` at the transaction execution boundary.
    ```csharp
    using System;
    using System.Threading;
    using System.Threading.Tasks;
    using EricksonLopez.Transaction;

    // Before: Swallowed cancellation inside delegate still committed transaction
    // await txManager.ExecuteAsync(async ctx => { try { await Task.Delay(1000, ct); } catch (OperationCanceledException) { } }, cancellationToken: ct);

    // After: Cancellation signal triggers OperationCanceledException before commit and rolls back
    try
    {
        await txManager.ExecuteAsync(static async (ctx, token) => await Task.Yield(), cancellationToken: ct);
    }
    catch (OperationCanceledException)
    {
        // Work cleanly rolled back at transaction boundary
    }
    ```

- **BC-016: `TransactionManager` Constructor Binary Signature (`ApiCompat CP0002`)**
  - **Component**: `TransactionManager` (`src/EricksonLopez.Transaction/TransactionManager.cs:47-55`)
  - **Previous State**: Constructor in `2.0.0` accepted `(IDbConnectionFactory, ILogger<TransactionManager>?, IEnumerable<IDatabaseDialect>?)`.
  - **Current State**: Constructor accepts `(IDbConnectionFactory, ILogger<TransactionManager>?, IEnumerable<IDatabaseDialect>?, IEnumerable<ITransactionLifecycleInterceptor>? = null)` (`ADR-036`).
  - **Impact**: Pre-compiled third-party assemblies calling the 3-parameter constructor fail with `MissingMethodException` without recompilation (source compatibility preserved).
  - **Migration**: Recompile consuming assemblies against `3.0.0` (see `docs/migration-v3.md`).
    ```csharp
    using System.Collections.Generic;
    using EricksonLopez.Transaction;
    using Microsoft.Extensions.Logging.Abstractions;

    // Before: 3-parameter binary constructor in 2.0.0
    // var manager = new TransactionManager(connectionFactory, NullLogger<TransactionManager>.Instance, dialects: null);

    // After: Recompile for 4th optional ITransactionLifecycleInterceptor collection parameter
    var manager = new TransactionManager(
        connectionFactory,
        NullLogger<TransactionManager>.Instance,
        dialects: null,
        lifecycleInterceptors: []);
    ```

- **BC-017: Pure `.NET 10 LTS` (`net10.0`) Runtime Floor, Upstream Ecosystem Upgrades, & Transitive `Mediator` Dependency Removal**
  - **Component**: `Directory.Build.props`, `Directory.Packages.props`, all 14 runtime/testing packages (`net10.0`), `src/EricksonLopez.Transaction.Analyzers/EricksonLopez.Transaction.Analyzers.csproj` (`netstandard2.0`), `src/EricksonLopez.Transaction.Mediator/EricksonLopez.Transaction.Mediator.csproj`, `src/EricksonLopez.Transaction.Result/EricksonLopez.Transaction.Result.csproj`
  - **Previous State**: Multi-targeted `net8.0;net9.0;net10.0`, depended on `EricksonLopez.Result` `3.0.0` and `EricksonLopez.Mediator` `2.0.0`, `EricksonLopez.Transaction.Mediator` referenced `EricksonLopez.Transaction.Result` and `Microsoft.Extensions.Logging.Abstractions` transitively, and architecture tests used `NetArchTest.Rules`.
  - **Current State**: Consolidated all 14 runtime and testing packages onto pure `.NET 10 LTS` (`net10.0`, `LangVersion=14.0`, unconditional `System.Threading.Lock`), upgraded `EricksonLopez.Result` to **`4.0.0`**, `EricksonLopez.Mediator` to **`3.0.0`**, `Microsoft.EntityFrameworkCore.*` to `10.0.12`, `Microsoft.Extensions.DependencyInjection*` and `System.Security.Cryptography.Pkcs` to `10.0.16`, removed `<ProjectReference>` to `EricksonLopez.Transaction.Result` and `<PackageReference Include="Microsoft.Extensions.Logging.Abstractions" />` from `Mediator.csproj`, and replaced `NetArchTest.Rules` with BCL `System.Reflection`. (`Analyzers` preserves `netstandard2.0`.)
  - **Impact**: Applications targeting EOL `net8.0`/`net9.0`, pinned to `EricksonLopez.Result` `3.x`/`EricksonLopez.Mediator` `2.x`, or relying on `Mediator` to transitively import `TransactionResultExtensions` fail restore/compilation.
  - **Migration**: Upgrade consuming projects to `net10.0`, `EricksonLopez.Result` `4.0.0`, and `EricksonLopez.Mediator` `3.0.0`, and add explicit `EricksonLopez.Transaction.Result` references where `ExecuteResultAsync` is used.
    ```csharp
    using System;
    using System.Runtime.InteropServices;

    // Before: Multi-targeted net8.0;net9.0;net10.0 with Result 3.0.0 and Mediator 2.0.0
    // <TargetFrameworks>net8.0;net9.0;net10.0</TargetFrameworks>

    // After: Pure .NET 10 LTS (net10.0) runtime floor
    if (!RuntimeInformation.FrameworkDescription.Contains(".NET 10", StringComparison.Ordinal))
    {
        throw new PlatformNotSupportedException("EricksonLopez.Transaction 3.0.0 requires .NET 10.0 or later.");
    }
    ```

- **BC-018: `OracleDialect` ODP.NET Trailing Semicolon Removal & Fail-Closed Read-Only Mode (`ADR-031`)**
  - **Component**: `OracleDialect` (`src/EricksonLopez.Transaction/Dialects/OracleDialect.cs:17-31`), `MySqlDialect` (`src/EricksonLopez.Transaction/Dialects/MySqlDialect.cs:22-55`)
  - **Previous State**: `OracleDialect` emitted trailing `;` on `SET TRANSACTION READ ONLY;`, `SAVEPOINT {name};`, and `ROLLBACK TO SAVEPOINT {name};` and both `OracleDialect` and `MySqlDialect` swallowed read-only failures silently in bare `catch {}` blocks.
  - **Current State**: Removed trailing `;` from `OracleDialect` SQL statements (preventing `ORA-00911` in `Oracle.ManagedDataAccess.Core`), removed bare `catch {}` swallowing in `OracleDialect` and `MySqlDialect` so read-only enforcement failures propagate fail-closed, and implemented `IPreBeginTransactionDialect` on `MySqlDialect` to issue `SET TRANSACTION READ ONLY;` prior to `BEGIN`.
  - **Impact**: Failures enforcing read-only mode on Oracle or MySQL now propagate exceptions instead of silently leaving connections writable, and Oracle savepoint/read-only SQL strings omit trailing semicolons.
  - **Migration**: Ensure database permissions and transaction configurations allow `SET TRANSACTION READ ONLY` when requesting `TransactionOptions.ReadOnlyMode`.
    ```csharp
    using System.Threading.Tasks;
    using EricksonLopez.Transaction;

    // Before: Read-only setup failures in Oracle/MySQL were silently swallowed leaving transactions read-write
    // After: Exceptions propagate fail-closed when Session / Driver rejects SET TRANSACTION READ ONLY
    await txManager.ExecuteAsync(
        static async ctx => { /* Read-only query execution */ await Task.CompletedTask; },
        TransactionOptions.ReadOnlyMode);
    ```

- **BC-019: `TransactionPipelineBehavior<TRequest, TResponse>` Generic Relaxation, Automatic CQRS `ICommand<TResponse>` Wrapping, and DI Constructor Shift**
  - **Component**: `TransactionPipelineBehavior` (`src/EricksonLopez.Transaction.Mediator/TransactionPipelineBehavior.cs:19-75`), `INonTransactionalCommand` (`src/EricksonLopez.Transaction.Mediator/INonTransactionalCommand.cs:9`), `INonAutoTransactionalCommand` (`src/EricksonLopez.Transaction.Mediator/INonAutoTransactionalCommand.cs:9`), `TransactionMediatorServiceCollectionExtensions` (`src/EricksonLopez.Transaction.Mediator/TransactionMediatorServiceCollectionExtensions.cs:20-45`)
  - **Previous State**: Constrained `TransactionPipelineBehavior<TRequest, TResponse>` to `where TRequest : ITransactionalCommand`, wrapped only explicit `ITransactionalCommand` types, exposed a single 2-arg constructor `(ITransactionManager, IEnumerable<ITransactionEnlistment>? = null)`, and registered duplicate behaviors on repeated `AddTransactionPipelineBehavior()` calls (`AddTransient`).
  - **Current State**: Relaxes generic constraint to `where TRequest : notnull`, introduces `IsTransactionalRequest(TRequest)` automatically wrapping **all CQRS `ICommand<TResponse>` requests** in database transactions unless opted out via `INonTransactionalCommand` / `INonAutoTransactionalCommand`, adds a 3-arg `[ActivatorUtilitiesConstructor]` `(ITransactionManager, IEnumerable<ITransactionEnlistment>?, TransactionPipelineOptions?)`, and switches registration to `TryAddEnumerable`.
  - **Impact**: Existing `ICommand<TResponse>` handlers that did not implement `ITransactionalCommand` (such as external HTTP/CPU commands or manually scoped transactions) are now automatically wrapped in database transactions, and pre-compiled generic specializations constrained to `ITransactionalCommand` change binary constraint signatures.
  - **Migration**: Implement `INonTransactionalCommand` (or `INonAutoTransactionalCommand` / `IDeferredTransactionalCommand`) on commands that must manage transactions manually or perform pre-DB I/O without holding a connection.
    ```csharp
    using EricksonLopez.Mediator;
    using EricksonLopez.Transaction.Mediator;

    // Before: Only ITransactionalCommand requests opened a pipeline transaction
    // public sealed record ExternalWebhookCommand(string Url) : ICommand<Unit>; // Ran non-transactionally

    // After: All ICommand<TResponse> requests run in transactions unless opted out via INonTransactionalCommand
    public sealed record ExternalWebhookCommand(string Url) : ICommand<Unit>, INonTransactionalCommand;
    ```

- **BC-020: Expanded Compile-Time Safety Analyzer `ELT001` (`ConnectionManipulationAnalyzer`)**
  - **Component**: `ConnectionManipulationAnalyzer` (`src/EricksonLopez.Transaction.Analyzers/ConnectionManipulationAnalyzer.cs:33-311`)
  - **Previous State**: `ELT001` (`DiagnosticSeverity.Error`) analyzed only direct `InvocationExpressionSyntax` member-access calls (`Close`, `Dispose`, `DisposeAsync`, `ChangeDatabase`, `BeginTransaction`, `BeginTransactionAsync`) on `ITransactionContext.Connection`.
  - **Current State**: Expands `ELT001` (`DiagnosticSeverity.Error`) to also flag `Open`, `OpenAsync`, `CloseAsync`, and `ChangeDatabaseAsync` on connections; `Commit`, `CommitAsync`, `Rollback`, `RollbackAsync`, `Dispose`, and `DisposeAsync` on `ITransactionContext.Transaction`/`ActiveTransaction`; `using` / `await using` statements and local declarations on context-managed connections/transactions; null-conditional `?.` invocations; local variable aliases up to depth 4; and `IDeferredTransactionContext` (`ActiveConnection` / `ActiveTransaction`).
  - **Impact**: Existing code consuming `EricksonLopez.Transaction.Analyzers` (under `TreatWarningsAsErrors` or default error severity) that wraps `ctx.Connection` in `using var`, calls `ctx.Transaction.CommitAsync()`, or aliases `var c = ctx.Connection` now fails compilation with `ELT001`.
  - **Migration**: Remove manual `using` disposal, `Open`/`Close`, and `Commit`/`Rollback` calls against context-managed `DbConnection`/`DbTransaction` handles and let `TransactionManager` own lifecycle state transitions.
    ```csharp
    using System.Data.Common;
    using System.Threading.Tasks;
    using EricksonLopez.Transaction;

    // Before: Using blocks or manual Transaction.Commit() on context properties slipped past ELT001
    // await using var conn = ctx.Connection; // Triggers compile error ELT001 in 3.0.0

    // After: Use ctx.Connection without manual disposal or lifecycle calls
    DbConnection connection = ctx.Connection;
    await using DbCommand cmd = connection.CreateCommand();
    cmd.Transaction = ctx.Transaction;
    cmd.CommandText = "SELECT 1";
    await cmd.ExecuteNonQueryAsync();
    ```

- **BC-021: Fail-Closed `TransactionOptions.Timeout <= TimeSpan.Zero` Validation & `BeginAsync` Scope Timeout Enforcement**
  - **Component**: `TransactionManager` (`src/EricksonLopez.Transaction/TransactionManager.cs:90,230,471-482`), `TransactionResultExtensions` (`src/EricksonLopez.Transaction.Result/TransactionResultExtensions.cs:150,196-207`), `TransactionPipelineBehavior` (`src/EricksonLopez.Transaction.Mediator/TransactionPipelineBehavior.cs:220-237`)
  - **Previous State**: `BeginAsync` ignored `TransactionOptions.Timeout`, and `ExecuteAsync` / `ExecuteResultAsync` deferred timeout validation to `new CancellationTokenSource(timeout)` (throwing `ArgumentOutOfRangeException` on negative values, while silently firing immediately on `TimeSpan.Zero`).
  - **Current State**: Eagerly enforces `ValidateOptions` across `BeginAsync`, `ExecuteAsync`, `ExecuteResultAsync`, and `TransactionPipelineBehavior.Handle`, throwing `ArgumentOutOfRangeException` for any non-null `Timeout <= TimeSpan.Zero` (except `Timeout.InfiniteTimeSpan`), AND attaches/cleans up scope timeout cancellation inside `BeginAsync` itself.
  - **Impact**: Callers passing `TimeSpan.Zero` or negative timeouts fail immediately with `ArgumentOutOfRangeException`, and explicit `BeginAsync(TransactionOptions.WithTimeout(...))` callers now have the timeout enforced across the transaction scope.
  - **Migration**: Pass positive durations (`> TimeSpan.Zero`) or `Timeout.InfiniteTimeSpan` to `TransactionOptions.Timeout` / `TransactionOptions.WithTimeout(...)`.
    ```csharp
    using System;
    using EricksonLopez.Transaction;

    // Before: TimeSpan.Zero triggered immediate cancellation and BeginAsync ignored Timeout
    // var opts = TransactionOptions.WithTimeout(TimeSpan.Zero);

    // After: Positive timeout or Timeout.InfiniteTimeSpan required everywhere
    var validOpts = TransactionOptions.WithTimeout(TimeSpan.FromSeconds(30));
    ```

- **BC-022: Savepoint Failure Parent Poisoning (`SavepointTransactionScope`), Strict State Guards, and `FakeTransactionManager` Parity**
  - **Component**: `SavepointTransactionScope` (`src/EricksonLopez.Transaction/Internal/SavepointTransactionScope.cs:43,70,81,105`), `FakeTransaction` (`src/EricksonLopez.Transaction.Testing/FakeTransaction.cs:97,152,178`), `FakeTransactionManager` (`src/EricksonLopez.Transaction.Testing/FakeTransactionManager.cs`)
  - **Previous State**: `SavepointTransactionScope` silently swallowed savepoint rollback exceptions during `DisposeAsync()`, permitted calling `CommitAsync`/`RollbackAsync` on already committed/rolled-back scopes, `FakeTransaction` lacked state-transition / rollback-only enforcement, and `FakeTransactionManager` did not enforce timeouts, suppressed context rejection, or `AsyncLocal` scope restoration.
  - **Current State**: `SavepointTransactionScope` now enforces `TransactionStateException` on invalid `CommitAsync`/`RollbackAsync` transitions and calls `_parentContext.SetRollbackOnly(...)` whenever an explicit or auto-disposal savepoint rollback fails (causing the parent commit to abort with `TransactionCommitException`). `FakeTransaction` enforces `TransactionStateException`, `IsRollbackOnly`, enlistment hooks, and suppressed-context guards, and `FakeTransactionManager` mirrors `TransactionManager`'s `Suppress` rejection, `Timeout`, and ambient stack semantics.
  - **Impact**: Outer transactions can no longer silently commit half-applied state after a failed inner savepoint rollback; unit tests double-committing scopes, rolling back committed fakes, or passing `ITransactionContext` delegates with `Suppress` to `FakeTransactionManager` fail fast with `TransactionStateException` / `InvalidOperationException`.
  - **Migration**: Avoid swallowing savepoint failures while expecting the outer transaction to commit, call `CommitAsync`/`RollbackAsync` once per scope, and align test expectations with `FakeTransactionManager`'s production parity.
    ```csharp
    using System;
    using EricksonLopez.Transaction;
    using EricksonLopez.Transaction.Exceptions;

    // Before: Failed savepoint disposal rollback was swallowed silently and double Rollback/Commit on scopes was unchecked
    // After: Failed savepoint rollback marks parent rollback-only; CommitAsync aborts with TransactionCommitException
    try
    {
        await txManager.ExecuteAsync(static async outer => { await outer.CreateSavepointAsync("sp_step1"); });
    }
    catch (TransactionCommitException ex) when (!ex.IsAmbiguous)
    {
        // Parent rolled back safely after inner poisoning
    }
    ```

- **BC-023: Ambiguous Commit & Post-Commit Non-Retriability Across All 6 Dialect `*ErrorClassifier.IsTransient` Methods**
  - **Component**: `PostgreSqlErrorClassifier` (`src/EricksonLopez.Transaction.PostgreSql/PostgreSqlErrorClassifier.cs:99-165`), `SqlServerErrorClassifier`, `MySqlErrorClassifier`, `MariaDbErrorClassifier`, `OracleErrorClassifier`, `SqliteErrorClassifier`
  - **Previous State**: Dialect `IsTransient` methods recursed into `exception.InnerException` without checking outer transaction ambiguity, causing a transient SQL error wrapped inside `TransactionCommitException { IsAmbiguous: true }` or `TransactionPostCommitException` to return `true` for blind retry; `PostgreSql` omitted `55P03`/`53300`/`08*`, `SqlServer` omitted `1222`, and `Oracle` omitted `ORA-30006`.
  - **Current State**: All 6 provider `IsTransient` methods inspect the full exception chain (and `AggregateException.InnerExceptions`) and unconditionally return **`false`** whenever `TransactionCommitException { IsAmbiguous: true }` or `TransactionPostCommitException` is present, while expanding non-ambiguous lock-timeout coverage (`55P03`/`53300` in PostgreSQL, `1222` in SQL Server, `ORA-30006` in Oracle).
  - **Impact**: Retry policies delegating to provider `*ErrorClassifier.IsTransient` no longer blindly retry operations after an ambiguous commit or post-commit failure.
  - **Migration**: Route `TransactionCommitException { IsAmbiguous: true }` outcomes to `PollyTransactionExtensions.HandleAmbiguousCommit()` reconciliation / idempotency verification rather than transient SQL retries.
    ```csharp
    using System;
    using EricksonLopez.Transaction.Exceptions;
    using EricksonLopez.Transaction.PostgreSql;

    // Before: Ambiguous commit wrapping a transient Socket/Postgres inner exception returned IsTransient == true
    // After: Always returns false on TransactionCommitException { IsAmbiguous: true } or TransactionPostCommitException
    var ambiguousCommit = new TransactionCommitException("Ambiguous commit", new TimeoutException(), isAmbiguous: true);
    bool shouldBlindRetry = PostgreSqlErrorClassifier.IsTransient(ambiguousCommit); // Always false
    ```

- **BC-024: Connection Ownership & SQL Input Guards in `DbContextTransactionExtensions` and `TransactionDapperExtensions`**
  - **Component**: `DbContextTransactionExtensions.UseTransactionAsync` (`src/EricksonLopez.Transaction.EntityFrameworkCore/DbContextTransactionExtensions.cs:26-65`), `TransactionDapperExtensions` (`src/EricksonLopez.Transaction.Dapper/TransactionDapperExtensions.cs:110-490`)
  - **Previous State**: `UseTransactionAsync` blindly called `dbContext.Database.UseTransactionAsync(transactionContext.Transaction)` without binding or verifying the underlying `DbConnection` ownership, and `TransactionDapperExtensions` query/execute methods relied on `AsCommand` only without upfront `ArgumentException.ThrowIfNullOrWhiteSpace(sql)` (nor materialized deferred transactions).
  - **Current State**: `UseTransactionAsync` binds `dbContext.Database.SetDbConnection(activeConnection, contextOwnsConnection: false)` when closed/unset and throws `InvalidOperationException` if `dbContext` is already bound to a different open `DbConnection` (also awaiting `IDeferredTransactionContext.EnsureMaterializedAsync`); all `TransactionDapperExtensions` methods enforce `ArgumentException.ThrowIfNullOrWhiteSpace(sql)`.
  - **Impact**: Sharing a `DbContext` already opened on an unrelated `DbConnection` fails fast with `InvalidOperationException`, and Dapper extensions throw `ArgumentNullException` / `ArgumentException` immediately on null/whitespace SQL.
  - **Migration**: Leave `DbContext` connection closed (or share the ambient connection) prior to `UseTransactionAsync` and pass non-whitespace SQL queries to Dapper extensions.
    ```csharp
    using System.Threading;
    using System.Threading.Tasks;
    using EricksonLopez.Transaction;
    using EricksonLopez.Transaction.EntityFrameworkCore;
    using Microsoft.EntityFrameworkCore;

    // Before: UseTransactionAsync did not verify conflicting open DbConnections on DbContext
    // After: Configure DbContext closed or share the active context connection before enlistment
    await txManager.ExecuteAsync(async ctx =>
    {
        await dbContext.UseTransactionAsync(ctx, CancellationToken.None);
    });
    ```

### Added
- **Initial NuGet Release of Satellite Packages**: First official NuGet publication of `EricksonLopez.Transaction.Analyzers` (`netstandard2.0`), `EricksonLopez.Transaction.EntityFrameworkCore` (`net10.0`), `EricksonLopez.Transaction.Mediator` (`net10.0`), and `EricksonLopez.Transaction.Resilience` (`net10.0`) aligned in lockstep at `3.0.0`.
- **Deferred Connection & Transaction Acquisition (`ADR-034`)**: `TransactionOptions.DeferAcquisition` (`TransactionOptions.Deferred`), `IDeferredTransactionContext`, `IDeferredTransactionUnitOfWork` (`DeferredTransactionUnitOfWork`), `PostgreSqlTransactionManager`, and `PostgreSqlTransactionOptions.DeferAcquisitionByDefault` eliminate idle-in-transaction pool checkouts during slow pre-database KDF/HTTP workflows.
- **Autonomous Transactions (`ADR-035`)**: `IAutonomousTransactionRunner` (`AutonomousTransactionRunner`), `TransactionOptions.Autonomous`, and `FakeAutonomousTransactionRunner` execute durable audit/lockout writes on isolated physical connections (`RequireNew`) with full `TransactionOptions.Timeout` enforcement.
- **Session Lifecycle Interceptors (`ADR-036`)**: `ITransactionLifecycleInterceptor` enables deterministic session configuration (such as PostgreSQL `set_config(..., true)` for multi-tenant Row-Level Security) immediately upon physical transaction opening across both eager and deferred transactions.
- **Declarative Mediator Policies (`ADR-037`)**: `IDeferredTransactionalCommand`, `INonAutoTransactionalCommand`, `INonTransactionalCommand`, `ICommitOnFailureCommand`, `IConditionalCommitCommand<TResponse>`, `TransactionPipelineOptions`, and `TransactionOptions.CommitOnFailure`.
- **Polly v8 Resilience Pipeline Support**: Added `PollyTransactionExtensions.HandleAmbiguousCommit(this PredicateBuilder)` and `HandleAmbiguousCommit<TResult>(this PredicateBuilder<TResult>)` on `.NET 10 LTS` (`net10.0`) in `EricksonLopez.Transaction.Resilience`.

### Fixed
- **Deferred Interceptor Reentrancy & Concurrency Safety**: Eliminated reentrancy deadlock when `ITransactionLifecycleInterceptor` executes SQL via `TransactionDapperExtensions` during deferred materialization while gating concurrent threads until interceptors finish.
- **State Machine & Scope Lifecycle Hardening**: Added lock-free CAS retry loops in `TransactionStateMachine`, guarded outside-gate cancellation, isolated `Suppress` per manager instance while supporting new transactions inside `Suppress`, sanitized descriptive `TransactionName` savepoint identifiers, and prevented failed-open connection leaks in all 6 provider connection factories and `DelegateDbConnectionFactory`.
- **Dapper, Result & Packaging Integrity**: Eliminated `CancellationTokenSource` leaks in `AsCommand` and premature disposal in `QueryMultipleAsync`/`ExecuteReaderAsync`; fixed parameterless `ExecuteResultAsync` under `Suppress`; packaged `EricksonLopez.Transaction.Analyzers` under `analyzers/dotnet/cs`.
- **Connection Ownership & Scope Lifecycle Hardening**: Added `TransactionOptions.OwnsConnection`, pre-materialization ambient stack installation via `AmbientScopeNode`, and parent restoration prior to inner disposal in `AmbientTransactionScope.DisposeAsync`.

## [2.0.0] - 2026-09-24

### Breaking Changes
- **BC-001: ITransactionContext Interface Expansion**
  - **Component**: src/EricksonLopez.Transaction.Abstractions/ITransactionContext.cs:32
  - **Previous State**: ITransactionContext only contained connection, transaction, state, isolation level, cancellation token, and enlistment operations.
  - **Current State**: Added bool IsRollbackOnly { get; } and void SetRollbackOnly(string reason); to public interface ITransactionContext without default implementations.
  - **Impact**: Third-party classes and test doubles implementing ITransactionContext. Fails compilation with CS0535.
  - **Migration**: Implement the two new members on custom ITransactionContext implementations, or use FakeTransactionContext from EricksonLopez.Transaction.Testing.
    ```csharp
    // Before: Custom context implementation without rollback-only members
    public class CustomTransactionContext : ITransactionContext
    {
        public Guid TransactionId => Guid.NewGuid();
        public DbConnection Connection { get; }
        public DbTransaction Transaction { get; }
        public TransactionState State => TransactionState.Active;
        public TransactionIsolationLevel IsolationLevel => TransactionIsolationLevel.ReadCommitted;
        public CancellationToken CancellationToken => CancellationToken.None;
        public IReadOnlyList<ITransactionEnlistment> Enlistments => Array.Empty<ITransactionEnlistment>();
        public Task<ISavepoint> CreateSavepointAsync(string name, CancellationToken ct = default) => throw new NotSupportedException();
        public void Enlist(ITransactionEnlistment enlistment) { }
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    // After: Implements IsRollbackOnly and SetRollbackOnly(string reason)
    public class CustomTransactionContext : ITransactionContext
    {
        public Guid TransactionId => Guid.NewGuid();
        public DbConnection Connection { get; }
        public DbTransaction Transaction { get; }
        public TransactionState State => TransactionState.Active;
        public TransactionIsolationLevel IsolationLevel => TransactionIsolationLevel.ReadCommitted;
        public CancellationToken CancellationToken => CancellationToken.None;
        public IReadOnlyList<ITransactionEnlistment> Enlistments => Array.Empty<ITransactionEnlistment>();
        public bool IsRollbackOnly { get; private set; }
        public Task<ISavepoint> CreateSavepointAsync(string name, CancellationToken ct = default) => throw new NotSupportedException();
        public void SetRollbackOnly(string reason) => IsRollbackOnly = true;
        public void Enlist(ITransactionEnlistment enlistment) { }
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
    ```

- **BC-002: PostgreSqlConnectionFactory.CreateConnection Return State**
  - **Component**: src/EricksonLopez.Transaction.PostgreSql/PostgreSqlConnectionFactory.cs:28
  - **Previous State**: Called _dataSource.OpenConnection(), returning a connection in ConnectionState.Open.
  - **Current State**: Calls _dataSource.CreateConnection(), returning an unopened connection in ConnectionState.Closed in strict compliance with IDbConnectionFactory.CreateConnection().
  - **Impact**: Code invoking synchronous factory.CreateConnection() and immediately issuing SQL queries or commands without opening the connection first.
  - **Migration**: Call await factory.CreateConnectionAsync(ct) to obtain an open connection asynchronously, or call connection.Open() before executing commands on the connection returned by CreateConnection().
    ```csharp
    // Before: CreateConnection() returned an opened connection
    using var conn = factory.CreateConnection();
    using var cmd = conn.CreateCommand();
    cmd.CommandText = "SELECT 1";
    cmd.ExecuteScalar();

    // After: Must explicitly open connection or use asynchronous CreateConnectionAsync
    await using var conn = await factory.CreateConnectionAsync(cancellationToken);
    await using var cmd = conn.CreateCommand();
    cmd.CommandText = "SELECT 1";
    await cmd.ExecuteScalarAsync(cancellationToken);
    ```

- **BC-003: TransactionPostCommitException Exception Hierarchy Shift**
  - **Component**: src/EricksonLopez.Transaction.Abstractions/Exceptions/TransactionPostCommitException.cs:18
  - **Previous State**: Post-commit hook exceptions were caught in the primary commit try-block, throwing TransactionCommitException with isAmbiguous: true and marking the transaction as Failed.
  - **Current State**: Physical commit persists successfully, leaving the state machine in TransactionState.Committed. Subsequent post-commit hook failures throw TransactionPostCommitException (which derives from TransactionException, NOT TransactionCommitException).
  - **Impact**: Consumers wrapping CommitAsync() or ExecuteAsync() in catch (TransactionCommitException).
  - **Migration**: Add a catch handler for TransactionPostCommitException prior to TransactionCommitException. Do not attempt database rollbacks in this handler because physical database persistence has already irrevocably succeeded.
    ```csharp
    // Before: Caught TransactionCommitException for post-commit failures
    try
    {
        await txManager.ExecuteAsync(async ctx => await ProcessAsync(ctx), cancellationToken: ct);
    }
    catch (TransactionCommitException ex)
    {
        // Incorrectly assumed transaction failed to commit to database
        await HandleFailureAsync(ex);
    }

    // After: Distinct handling for post-commit hook failures vs physical commit failures
    try
    {
        await txManager.ExecuteAsync(async ctx => await ProcessAsync(ctx), cancellationToken: ct);
    }
    catch (TransactionPostCommitException ex)
    {
        // Database commit irrevocably succeeded; only background hook failed
        logger.LogWarning(ex, "Transaction committed but enlistment hook failed");
    }
    catch (TransactionCommitException ex)
    {
        // Physical database transaction commit failed
        await HandleFailureAsync(ex);
    }
    ```

- **BC-004: TransactionCommitException.IsAmbiguous Semantics Refinement**
  - **Component**: src/EricksonLopez.Transaction/TransactionManager.cs:142
  - **Previous State**: Any exception during CommitAsync unconditionally set isAmbiguous: true.
  - **Current State**: Failures during BeforeCommitAsync hooks or cancellation before the commit command is dispatched across the database socket set isAmbiguous: false. Only socket-level dispatch failures set isAmbiguous: true.
  - **Impact**: Custom retry policies or Polly policies inspecting ex.IsAmbiguous.
  - **Migration**: Review reconciliation policies. Pre-dispatch exceptions (IsAmbiguous == false) should be handled via normal transient retry, whereas post-dispatch ambiguous outcomes (IsAmbiguous == true) require idempotency verification.
    ```csharp
    // Before: All commit exceptions marked ambiguous
    catch (TransactionCommitException ex) when (ex.IsAmbiguous)
    {
        await RunReconciliationCompensationAsync();
    }

    // After: Only socket-level network dropouts during commit are ambiguous
    catch (TransactionCommitException ex) when (ex.IsAmbiguous)
    {
        // Requires idempotency verification before retrying
        await VerifyCommitStateOrCompensateAsync();
    }
    catch (TransactionCommitException ex)
    {
        // Pre-dispatch failure (e.g., BeforeCommit hook error); safe to retry or abort
        await AbortOperationAsync();
    }
    ```

- **BC-005: NestedTransactionBehavior.JoinExisting Parent Rollback Enforcement**
  - **Component**: src/EricksonLopez.Transaction/Internal/JoinExistingTransactionScope.cs:45
  - **Previous State**: Inner JoinExisting scope rollbacks were local to the inner scope adapter; parent transactions could still commit successfully.
  - **Current State**: If an inner JoinExisting scope calls RollbackAsync() or is disposed without committing, it sets IsRollbackOnly = true on the parent context. When the parent calls CommitAsync(), it aborts, rolls back physically, and throws TransactionCommitException.
  - **Impact**: Workflows relying on inner JoinExisting scope exceptions being swallowed to allow the outer transaction to commit partial work.
  - **Migration**: If an inner operation must allow isolated failure without rolling back the enclosing transaction, configure its options with NestedTransactionBehavior.UseSavepoint instead of JoinExisting.
    ```csharp
    // Before: Swallowed inner scope error allowed outer transaction to commit
    await txManager.ExecuteAsync(async outer =>
    {
        try
        {
            await txManager.ExecuteAsync(async inner =>
            {
                throw new InvalidOperationException("Inner failed");
            }, new TransactionOptions { NestedBehavior = NestedTransactionBehavior.JoinExisting });
        }
        catch { /* swallowed */ }
        // Outer proceeded to commit partial state
    });

    // After: Use Savepoint if inner scope failure should not invalidate outer transaction
    await txManager.ExecuteAsync(async outer =>
    {
        try
        {
            await txManager.ExecuteAsync(async inner =>
            {
                throw new InvalidOperationException("Inner failed");
            }, new TransactionOptions { NestedBehavior = NestedTransactionBehavior.UseSavepoint });
        }
        catch
        {
            // Savepoint rolled back; outer transaction remains healthy to commit
        }
    });
    ```

- **BC-006: Savepoint Name ASCII and 128-Character Validation**
  - **Component**: src/EricksonLopez.Transaction/Internal/Savepoint.cs:27
  - **Previous State**: char.IsLetterOrDigit permitted Unicode characters from non-Latin scripts, with no maximum length restriction.
  - **Current State**: Only ASCII characters [a-zA-Z0-9_] with a maximum length of 128 characters are accepted. Invalid inputs throw ArgumentException.
  - **Impact**: Systems dynamically generating savepoint names containing Unicode characters or strings exceeding 128 characters.
  - **Migration**: Restrict custom savepoint names to ASCII letters, numbers, and underscores, truncated to 128 characters.
    ```csharp
    // Before: Non-ASCII characters or names > 128 chars were allowed
    var sp = await tx.CreateSavepointAsync("sp_non_ascii_identifier_\u00E9\u00FC_001");

    // After: Restrict savepoint names to ASCII alphanumeric and underscores <= 128 chars
    var sp = await tx.CreateSavepointAsync("sp_checkpoint_001");
    ```

- **BC-007: TransactionContext Post-Disposal Property Guards**
  - **Component**: src/EricksonLopez.Transaction/Internal/TransactionContext.cs:66
  - **Previous State**: Properties returned the underlying objects even after context disposal.
  - **Current State**: Accessing Connection or Transaction after DisposeAsync() throws ObjectDisposedException.
  - **Impact**: Cleanup routines, background logging, or callbacks accessing context properties outside the active transaction boundary.
  - **Migration**: Inspect or capture connection/transaction references only while the transaction scope is active.
    ```csharp
    // Before: Accessing Connection/Transaction after disposal returned raw objects
    await using (var tx = await txManager.BeginAsync())
    {
        ctx = tx.Context;
    }
    var conn = ctx.Connection; // Returned disposed connection silently

    // After: Access connection/transaction exclusively inside active transaction scope
    await using var tx = await txManager.BeginAsync();
    var conn = tx.Context.Connection;
    await ExecuteCommandAsync(conn);
    ```

- **BC-008: TransactionalAttribute Decoupled from Runtime Pipeline**
  - **Component**: src/EricksonLopez.Transaction.Mediator/TransactionPipelineBehavior.cs:45
  - **Previous State**: Reflection was used to inspect [Transactional] on mediator request classes to apply custom TransactionOptions.
  - **Current State**: Reflection was eliminated to guarantee 100% Native AOT trimming compatibility. [Transactional] is now a metadata marker only. TransactionPipelineBehavior solely inspects ITransactionalCommandOptions.
  - **Impact**: Mediator commands relying on [Transactional(IsolationLevel, TimeoutSeconds)] to set non-default transaction options.
  - **Migration**: Implement ITransactionalCommandOptions on your command class to supply TransactionOptions functionally at runtime.
    ```csharp
    // Before: Runtime reflection configured transaction via attribute
    [Transactional(IsolationLevel.Serializable, TimeoutSeconds = 60)]
    public record PlaceOrderCommand(Guid OrderId) : IRequest<OrderResult>;

    // After: Implement ITransactionalCommandOptions for Native AOT zero-reflection configuration
    public record PlaceOrderCommand(Guid OrderId) : IRequest<OrderResult>, ITransactionalCommandOptions
    {
        public TransactionOptions TransactionOptions => new TransactionOptions
        {
            IsolationLevel = TransactionIsolationLevel.Serializable,
            Timeout = TimeSpan.FromSeconds(60)
        };
    }
    ```

- **BC-009: FakeTransaction Post-Disposal Operations Guarded**
  - **Component**: src/EricksonLopez.Transaction.Testing/FakeTransaction.cs:52
  - **Previous State**: Method calls succeeded silently on disposed fake transaction instances.
  - **Current State**: Invoking lifecycle operations on a disposed FakeTransaction throws ObjectDisposedException.
  - **Impact**: Test suites asserting or executing operations on disposed fake transactions.
  - **Migration**: Update test assertions to invoke lifecycle operations prior to disposing the FakeTransaction instance.
    ```csharp
    // Before: Operations on disposed FakeTransaction succeeded silently
    var fakeTx = new FakeTransaction();
    await fakeTx.DisposeAsync();
    await fakeTx.CommitAsync(); // Succeeded without error

    // After: Commit/Rollback/Savepoint must be executed prior to disposal
    var fakeTx = new FakeTransaction();
    await fakeTx.CommitAsync();
    await fakeTx.DisposeAsync();
    ```

- **BC-010: TransactionManager Constructor Binary Signature**
  - **Component**: src/EricksonLopez.Transaction/TransactionManager.cs:35
  - **Previous State**: Constructor accepted (IDbConnectionFactory, ILogger<TransactionManager>?).
  - **Current State**: Constructor signature is (IDbConnectionFactory, ILogger<TransactionManager>?, IEnumerable<IDatabaseDialect>?).
  - **Impact**: Pre-compiled third-party assemblies calling new TransactionManager(...) without recompilation.
  - **Migration**: Recompile consuming assemblies against the updated package. (Source code compatibility is preserved).
    ```csharp
    // Before: Accepted 2 parameters
    var manager = new TransactionManager(connectionFactory, logger);

    // After: Source compatible, but recompile callers for optional 3rd parameter
    var manager = new TransactionManager(connectionFactory, logger, dialects: null);
    ```

- **BC-011: FakeTransaction Constructor Binary Signature**
  - **Component**: src/EricksonLopez.Transaction.Testing/FakeTransaction.cs:22
  - **Previous State**: Constructor accepted (FakeTransactionContext?).
  - **Current State**: Constructor signature is (FakeTransactionContext?, Action?).
  - **Impact**: Pre-compiled third-party assemblies calling new FakeTransaction(...) without recompilation.
  - **Migration**: Recompile consuming test projects against the updated package. (Source code compatibility is preserved).
    ```csharp
    // Before: Accepted 1 parameter
    var fakeTx = new FakeTransaction(fakeContext);

    // After: Source compatible, but recompile callers for optional onDisposed action
    var fakeTx = new FakeTransaction(fakeContext, onDisposed: null);
    ```

- **BC-012: ConnectionManipulationAnalyzer Severity Error Build Failure**
  - **Component**: src/EricksonLopez.Transaction.Analyzers/ConnectionManipulationAnalyzer.cs:27
  - **Previous State**: No analyzer was present.
  - **Current State**: Code that directly calls .Close(), .Dispose(), .DisposeAsync(), .ChangeDatabase(), .BeginTransaction(), or .BeginTransactionAsync() on ITransactionContext.Connection will trigger compile-time error ELT001.
  - **Impact**: Projects consuming EricksonLopez.Transaction.Analyzers.
  - **Migration**: Remove manual connection lifecycle mutations and let TransactionManager handle connection state. If unavoidable, suppress ELT001 via #pragma warning disable ELT001.
    ```csharp
    // Before: Manually closing connection on transaction context compiled cleanly
    await txManager.ExecuteAsync(async ctx =>
    {
        await ctx.Connection.CloseAsync(); // Now triggers compile error ELT001
    });

    // After: Allow TransactionManager to govern connection lifecycle automatically
    await txManager.ExecuteAsync(async ctx =>
    {
        // Do not call Close/Dispose on ctx.Connection; manager closes it at scope end
        await DoWorkAsync(ctx.Connection);
    });
    ```

- **BC-013: EntityFrameworkCore and Resilience Target Framework Restriction**
  - **Component**: src/EricksonLopez.Transaction.EntityFrameworkCore/EricksonLopez.Transaction.EntityFrameworkCore.csproj:4
  - **Previous State**: Core transaction packages target net8.0;net9.0;net10.0.
  - **Current State**: EF Core and Resilience packages do not provide builds for net8.0 or net9.0, targeting .NET 10.0 exclusively.
  - **Impact**: Applications targeting .NET 8.0 or .NET 9.0 referencing these packages.
  - **Migration**: Target project must be upgraded to .NET 10.0 to reference EF Core and Resilience integration packages.
    ```xml
    <!-- Before: Project targeting .NET 8.0 referencing EF Core package -->
    <Project Sdk="Microsoft.NET.Sdk">
      <PropertyGroup>
        <TargetFramework>net8.0</TargetFramework>
      </PropertyGroup>
      <ItemGroup>
        <PackageReference Include="EricksonLopez.Transaction.EntityFrameworkCore" Version="1.0.0" />
      </ItemGroup>
    </Project>

    <!-- After: Upgrade consumer project to .NET 10.0 -->
    <Project Sdk="Microsoft.NET.Sdk">
      <PropertyGroup>
        <TargetFramework>net10.0</TargetFramework>
      </PropertyGroup>
      <ItemGroup>
        <PackageReference Include="EricksonLopez.Transaction.EntityFrameworkCore" Version="2.0.0" />
      </ItemGroup>
    </Project>
    ```

- **BC-014: TransactionStateMachine Committed State Locking**
  - **Component**: src/EricksonLopez.Transaction/Internal/TransactionStateMachine.cs:58
  - **Previous State**: Calling TransitionToFailed() on a committed transaction changed its state to Failed.
  - **Current State**: A committed transaction remains permanently in TransactionState.Committed; TransitionToFailed() is a no-op once committed.
  - **Impact**: Custom transaction coordinators or tests expecting state transitions to Failed after physical commit.
  - **Migration**: Inspect thrown exceptions (TransactionPostCommitException) rather than querying transaction.State to detect post-commit hook failures.
    ```csharp
    // Before: TransitionToFailed() could overwrite Committed state
    stateMachine.TransitionTo(TransactionState.Committed);
    stateMachine.TransitionToFailed(); // State became Failed

    // After: Committed state is permanent and immutable
    stateMachine.TransitionTo(TransactionState.Committed);
    stateMachine.TransitionToFailed(); // No-op; State remains Committed
    Assert.Equal(TransactionState.Committed, stateMachine.CurrentState);
    ```

### Added
- **Ecosystem Integrations**:
  - EricksonLopez.Transaction.EntityFrameworkCore: DbContextTransactionExtensions.UseTransactionAsync connecting EF Core DbContext to ambient ITransactionContext.
  - EricksonLopez.Transaction.Mediator: TransactionPipelineBehavior<TRequest, TResponse> with ITransactionalCommandOptions for runtime transaction options, [Transactional] as a documentation marker, and AddTransactionPipelineBehavior DI registration.
  - EricksonLopez.Transaction.Resilience: PollyTransactionExtensions.HandleAmbiguousCommit policy builder extension for transient retry and idempotency reconciliation around ambiguous commit boundaries.
  - EricksonLopez.Transaction.Analyzers: Roslyn Analyzer ELT001 (ConnectionManipulationAnalyzer) enforcing safe connection lifecycle usage and preventing direct manipulation of ITransactionContext.Connection.
- **Abstractions & Dialect Architecture**:
  - IDatabaseDialect: Interface abstracting database-specific savepoint syntax (GetSavepointCreationSql, GetSavepointRollbackSql, GetSavepointReleaseSql) and error classifiers across engines.
  - TransactionPostCommitException: Dedicated exception for enlistment AfterCommitAsync failures occurring after physical commit persistence.
  - TransactionOptions.SanitizeTelemetryMetadata: When enabled, redacts transaction.id and transaction.name tags in OpenTelemetry activity spans.
  - ITransactionContext.IsRollbackOnly and SetRollbackOnly(string reason): Explicit rollback-only marking on active transaction contexts.
- **Showcase Reference Implementation (samples/Showcase)**:
  - 11-level progressive executable showcase covering Conceptual Foundations (Level 00) through Enterprise Outbox & Idempotency Architecture (Level 10).
  - 100% Native AOT compliance and automated non-interactive execution mode (--all).
- **Architectural Decision Records**:
  - ADR-027 through ADR-031 documenting EF Core transaction enlistment, Polly resilience integration, Roslyn connection analyzer, pluggable database dialects, and Oracle dialect specification.
  - ADR-032: [TransactionalAttribute] as metadata marker — no runtime effect in TransactionPipelineBehavior. ITransactionalCommandOptions is the sole functional mechanism.
  - ADR-033: SanitizeTelemetryMetadata PII redaction scope — transaction.id and transaction.name span tag redaction only. SQL parameter redaction is out of scope.

### Changed
- **TransactionOptions.SanitizeTelemetryMetadata is now functionally implemented**: Previously this property existed in the API surface but was never read by the implementation. It now correctly redacts transaction.id and transaction.name from OpenTelemetry spans when enabled.
- **[TransactionalAttribute] XML documentation corrected**: The attribute is now explicitly documented as a metadata marker with no runtime effect. ITransactionalCommandOptions is documented as the functional mechanism.
- **docs/architecture.md Mediator sequence diagram corrected**: Removed the phantom Inspect [Transactional] Attribute step. The diagram now accurately shows Check ITransactionalCommandOptions (cast, no reflection).
- **README log messages corrected**: Two real [LoggerMessage] events are now documented (SuppressedScopeBeginning, TransactionTimeoutExceeded). Three fictitious log messages removed.
- **CHANGELOG multi-targeting claim corrected**: EntityFrameworkCore and Resilience target .NET 10.0 exclusively.
- **TransactionOptions.Default singleton behavior documented**: Default is a zero-allocation shared instance. Serializable and ReadOnlyMode are properties that create new instances on each access.
- **ADR-003 savepoint naming corrected**: Format is sp_ + 24 lowercase hex chars (first 24 of Guid.NewGuid().ToString("N")), not sp_{Guid}.
- **ADR-004 IsAmbiguous semantics corrected**: IsAmbiguous = true only when commit was dispatched to the database engine socket. Pre-dispatch failures set IsAmbiguous = false.

---

## [1.0.0] - 2026-08-29

### Added
- **Core Abstractions (EricksonLopez.Transaction.Abstractions)**:
  - ITransactionManager primary coordinator interface for explicit (BeginAsync) and automatic (ExecuteAsync) transaction lifecycle workflows.
  - Parameterless and context-receiving transactional execution overloads: ExecuteAsync(Func<Task>), ExecuteAsync(Func<ITransactionContext, Task>), ExecuteAsync<TResult>(Func<Task<TResult>>). and ExecuteAsync<TResult>(Func<ITransactionContext, Task<TResult>>).
  - ITransaction explicit transaction lifecycle handle with CommitAsync, RollbackAsync, and CreateSavepointAsync supporting IAsyncDisposable with automatic rollback on disposal if uncommitted.
  - ITransactionContext providing access to active DbConnection, DbTransaction, TransactionState, TransactionIsolationLevel, CancellationToken, and enlistment management.
  - ISavepoint contract enabling nested partial rollback and explicit release in engines supporting savepoint destruction.
  - ITransactionEnlistment participant lifecycle hooks (BeforeCommitAsync, AfterCommitAsync, AfterRollbackAsync, and OnExceptionAsync) with default implementations.
  - IDbConnectionFactory contract supporting both synchronous (CreateConnection) and asynchronous (CreateConnectionAsync) connection instantiation.
  - TransactionOptions immutable record supporting IsolationLevel, Timeout, ReadOnly, NestedBehavior, and TransactionName with static factory helpers (Default, Serializable, ReadOnlyMode, WithTimeout).
  - TransactionIsolationLevel enum spanning ReadUncommitted, ReadCommitted, RepeatableRead, Serializable, and Snapshot.
  - TransactionState deterministic state machine states (Created, Active, Committed, RolledBack, Failed, Disposed).
  - NestedTransactionBehavior enum specifying nested boundary semantics: UseSavepoint (default), RequireNew, Suppress, and JoinExisting.
  - Structured exception hierarchy under EricksonLopez.Transaction.Exceptions: TransactionException, TransactionCommitException (with IsAmbiguous classification), TransactionRollbackException, TransactionStateException, and TransactionTimeoutException.
- **Core Engine & Implementation (EricksonLopez.Transaction)**:
  - TransactionManager coordinating ambient AsyncLocal context flows, timeout propagation, and execution modes.
  - TransactionStateMachine enforcing strict, thread-safe, deterministic lifecycle state transitions.
  - PhysicalTransaction managing physical ADO.NET connection and transaction lifecycles, structured logging, and metrics recording.
  - Nested transaction scope adapters:
    - SavepointTransactionScope mapping nested boundaries into relational savepoints with partial rollback isolation.
    - JoinExistingTransactionScope providing all-or-nothing participation in outer transactional scopes.
    - SuppressedTransactionScope executing operations non-transactionally with automatic ambient context suspension and restoration upon disposal.
  - Physical read-only mode propagation (SET TRANSACTION READ ONLY; for PostgreSQL and MySQL session drivers) when TransactionOptions.ReadOnly is enabled.
  - High-performance zero-allocation structured diagnostic logging via [LoggerMessage].
  - OpenTelemetry distributed tracing (ActivitySource) and metric instruments (Meter) registered under "EricksonLopez.Transaction".
  - Microsoft Dependency Injection extensions (services.AddTransaction<TFactory>() and delegate-based registrations).
  - DelegateDbConnectionFactory wrapping caller-supplied synchronous and asynchronous connection factory delegates.
- **Dapper Integration (EricksonLopez.Transaction.Dapper)**:
  - context.AsCommand(...) building immutable, properly bound Dapper CommandDefinition structs with merged cancellation tokens.
  - High-performance asynchronous query and execution extensions on ITransactionContext: ExecuteAsync, QueryAsync<T>, QuerySingleOrDefaultAsync<T>, QueryFirstOrDefaultAsync<T>, QuerySingleAsync<T>, QueryFirstAsync<T>, and ExecuteScalarAsync<T>.
  - Multi-result set and raw reader extensions: QueryMultipleAsync returning SqlMapper.GridReader and ExecuteReaderAsync returning IDataReader.
- **Result Pattern Integration (EricksonLopez.Transaction.Result)**:
  - Integration with EricksonLopez.Result monad.
  - ExecuteResultAsync and ExecuteResultAsync<TValue> overloads for both parameterless and context-receiving operations with automatic commit on Result.Success and automatic rollback on Result.Failure without exception overhead.
- **Relational Database Provider Adapters**:
  - **PostgreSQL (EricksonLopez.Transaction.PostgreSql)**:
    - PostgreSqlConnectionFactory backed by NpgsqlDataSource.
    - PostgreSqlErrorClassifier diagnosing SQLSTATE error codes 40001 (serialization failure), 40P01 (deadlock), 25P02 (in-failed-transaction), 57014 (query canceled), 55P03 (lock timeout), and connection failures.
    - Dependency injection extensions: services.AddPostgreSqlTransaction(...).
  - **Microsoft SQL Server (EricksonLopez.Transaction.SqlServer)**:
    - SqlServerConnectionFactory backed by Microsoft.Data.SqlClient.
    - SqlServerErrorClassifier diagnosing Error Numbers 1205 (deadlock), 3960/3961 (snapshot conflicts), 1222 (lock request timeout), and network errors.
    - Dependency injection extensions: services.AddSqlServerTransaction(...).
  - **MySQL (EricksonLopez.Transaction.MySql)**:
    - MySqlConnectionFactory backed by MySqlConnector.
    - MySqlErrorClassifier diagnosing Error Numbers 1213 (deadlock), 1205 (lock wait timeout), and transient connection dropouts.
    - Dependency injection extensions: services.AddMySqlTransaction(...).
  - **MariaDB (EricksonLopez.Transaction.MariaDb)**:
    - MariaDbConnectionFactory backed by MySqlConnector.
    - MariaDbErrorClassifier diagnosing MariaDB concurrency conflicts and deadlock conditions.
    - Dependency injection extensions: services.AddMariaDbTransaction(...).
  - **Oracle Database (EricksonLopez.Transaction.Oracle)**:
    - OracleConnectionFactory backed by Oracle.ManagedDataAccess.Core.
    - OracleErrorClassifier diagnosing ORA-00060 (deadlock), ORA-08177 (serialization failure), ORA-30006 (lock timeout), and connection failures.
    - Dependency injection extensions: services.AddOracleTransaction(...).
  - **SQLite (EricksonLopez.Transaction.Sqlite)**:
    - SqliteConnectionFactory backed by Microsoft.Data.Sqlite.
    - SqliteErrorClassifier diagnosing SQLITE_BUSY (5) and SQLITE_LOCKED (6) contention.
    - Dependency injection extensions: services.AddSqliteTransaction(...).
- **Testing Doubles (EricksonLopez.Transaction.Testing)**:
  - FakeTransactionManager, FakeTransactionContext, and FakeTransaction for unit and integration testing without database dependencies.
  - Failure injection and assertion inspection via StartedTransactions, CreatedSavepoints, CommitCount, RollbackCount, ExceptionToThrowOnCommit, and ExceptionToThrowOnRollback.
- **Cross-Cutting Quality & Compliance Architecture**:
  - Multi-targeting for .NET 8.0, .NET 9.0, and .NET 10.0 across core solution packages (Abstractions, Transaction, Mediator, Result, Dapper, Testing, Analyzers, and all dialect providers). **EricksonLopez.Transaction.EntityFrameworkCore** and **EricksonLopez.Transaction.Resilience** target .NET 10.0 exclusively.
  - Native AOT trimming compatibility enforced with <IsAotCompatible>true</IsAotCompatible> and verified by EricksonLopez.Transaction.AotSmokeTest.
  - Strong-name signing across all assemblies (SignAssembly=true) using EricksonLopez.snk.
  - Architecture Decision Records (ADR-001 through ADR-026) documenting transactional semantics, error classification, telemetry invariants, and architectural guardrails.

---

[Unreleased]: https://github.com/ericksonlopezf/dotnet-transaction/compare/v3.0.0...HEAD
[3.0.0]: https://github.com/ericksonlopezf/dotnet-transaction/compare/v2.0.0...v3.0.0
[2.0.0]: https://github.com/ericksonlopezf/dotnet-transaction/compare/v1.0.0...v2.0.0
[1.0.0]: https://github.com/ericksonlopezf/dotnet-transaction/releases/tag/v1.0.0
