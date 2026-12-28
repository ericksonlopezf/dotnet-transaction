# EricksonLopez.Transaction — Comprehensive Public API Inventory

> **Author:** Erickson Lopez ([ericksonlopezf@gmail.com](mailto:ericksonlopezf@gmail.com))  
> **Repository:** [github.com/ericksonlopezf/dotnet-transaction](https://github.com/ericksonlopezf/dotnet-transaction)  
> **Standard:** Complete Public API Surface of Core and Infrastructure Packages (67 Types)

---

## Overview

This inventory represents the **sole authoritative catalog** of all **67 public types** (interfaces, options, exceptions, coordinators, pipeline policies, test doubles, analyzers, and extension methods) exported across the 15 NuGet packages of the `EricksonLopez.Transaction` `v3.0.0` ecosystem.

---

## 1. `EricksonLopez.Transaction.Abstractions` (Tier 0 — Pure BCL Contracts, 21 Types)

**Namespace:** `EricksonLopez.Transaction`  
**Assembly:** `EricksonLopez.Transaction.Abstractions.dll`  
**Target Frameworks:** `net10.0`  
**Dependencies:** None (Pure BCL)

### Core Interfaces (11)
| Type | Kind | Description | Key Members |
|---|---|---|---|
| `ITransactionManager` | `interface` | Primary coordinator for creating, executing, and orchestrating database transaction boundaries. | `CurrentContext`, `BeginAsync`, `ExecuteAsync` (4 overloads) |
| `ITransaction` | `interface : IAsyncDisposable` | Explicit handle to an active database transaction lifecycle. | `TransactionId`, `Context`, `State`, `CommitAsync`, `RollbackAsync`, `CreateSavepointAsync` |
| `ITransactionContext` | `interface : IAsyncDisposable` | Execution context containing active `DbConnection`, `DbTransaction`, state, cancellation tokens, and enlistment hooks. | `TransactionId`, `Connection`, `Transaction`, `State`, `IsolationLevel`, `CancellationToken`, `Enlistments`, `IsRollbackOnly`, `SetRollbackOnly`, `CreateSavepointAsync`, `Enlist` |
| `IDeferredTransactionContext` | `interface : ITransactionContext` | Lazily materialized transaction context delaying connection checkout until first SQL execution. | `IsMaterialized`, `ActiveConnection`, `ActiveTransaction`, `EnsureMaterializedAsync` |
| `IDeferredTransactionUnitOfWork` | `interface` | Scoped unit-of-work coordinator for inspecting or materializing deferred ambient transactions. | `CurrentContext`, `HasMaterializedTransaction`, `EnsureTransactionAsync`, `BeginExplicitTransactionAsync` |
| `IAutonomousTransactionRunner` | `interface` | Coordinator executing durable operations on an independent physical connection (`RequireNew`) surviving outer rollbacks. | `ExecuteAsync` (4 overloads) |
| `ISavepoint` | `interface : IAsyncDisposable` | Named transactional savepoint allowing partial rollback without aborting the outer transaction. | `Name`, `RollbackAsync`, `ReleaseAsync` |
| `ITransactionEnlistment` | `interface` | Contract for lifecycle participation in transaction commit, rollback, and exception stages. | `BeforeCommitAsync`, `AfterCommitAsync`, `AfterRollbackAsync`, `OnExceptionAsync` |
| `ITransactionLifecycleInterceptor` | `interface` | Session-configuration hook invoked immediately after a physical transaction opens (e.g., PostgreSQL RLS `set_config`). | `OnTransactionOpenedAsync` |
| `IDbConnectionFactory` | `interface` | Contract for creating open async or unopened sync database connections. | `CreateConnectionAsync`, `CreateConnection` |
| `IDatabaseDialect` | `interface` | Contract abstracting provider-specific SQL syntax for savepoints and read-only transactions. | `CanHandle`, `ApplyReadOnlyModeAsync`, `GetSavepointCreationSql`, `GetSavepointRollbackSql`, `GetSavepointReleaseSql` |

### Configuration Records & Enums (4)
| Type | Kind | Description | Values / Properties |
|---|---|---|---|
| `TransactionOptions` | `sealed record` | Immutable configuration record for transaction execution. | `IsolationLevel`, `Timeout`, `ReadOnly`, `NestedBehavior`, `TransactionName`, `SanitizeTelemetryMetadata`, `OwnsConnection`, `DeferAcquisition`, `CommitOnFailure`, `Default`, `Serializable`, `ReadOnlyMode`, `Deferred`, `Autonomous`, `WithTimeout(TimeSpan)` |
| `TransactionIsolationLevel` | `enum` | Locking and isolation levels for transactions. | `Unspecified (0)`, `ReadUncommitted (1)`, `ReadCommitted (2)`, `RepeatableRead (3)`, `Serializable (4)`, `Snapshot (5)` |
| `NestedTransactionBehavior` | `enum` | Strategy when executing inside an already active ambient transaction. | `UseSavepoint (0)`, `RequireNew (1)`, `Suppress (2)`, `JoinExisting (3)` |
| `TransactionState` | `enum` | Deterministic transaction lifecycle states. | `Created (0)`, `Active (1)`, `Committed (2)`, `RolledBack (3)`, `Failed (4)`, `Disposed (5)` |

### Exceptions (6)
**Namespace:** `EricksonLopez.Transaction.Exceptions`

| Type | Base Type | Description | Key Properties |
|---|---|---|---|
| `TransactionException` | `Exception` | Base exception for all transaction coordinator faults. | Standard exception constructors `()`, `(string)`, `(string, Exception)` |
| `TransactionCommitException` | `TransactionException` | Thrown when commit fails or commit outcome is uncertain due to post-dispatch network/timeout fault. | `IsAmbiguous: bool` |
| `TransactionPostCommitException` | `TransactionException` | Thrown when physical database commit succeeded durably, but one or more post-commit hooks threw. | `InnerException` |
| `TransactionRollbackException` | `TransactionException` | Thrown when an explicit rollback fails during teardown. | `InnerException` |
| `TransactionStateException` | `TransactionException` | Thrown when an invalid lifecycle state transition is attempted. | `ActualState: TransactionState`, `AttemptedOperation: string?` |
| `TransactionTimeoutException` | `TransactionException` | Thrown when execution exceeds configured `TransactionOptions.Timeout`. | `Timeout: TimeSpan` |

---

## 2. `EricksonLopez.Transaction` (Tier 1 — Core Engine, 6 Types)

**Assembly:** `EricksonLopez.Transaction.dll`  
**Target Frameworks:** `net10.0`  
**Dependencies:** `EricksonLopez.Transaction.Abstractions`, `Microsoft.Extensions.DependencyInjection.Abstractions`, `Microsoft.Extensions.Options`, `Microsoft.Extensions.Logging.Abstractions`, `OpenTelemetry.Api`

| Type | Namespace | Kind | Description | Key Members |
|---|---|---|---|---|
| `TransactionManager` | `EricksonLopez.Transaction` | `partial class : ITransactionManager` | Production transaction coordinator supporting eager/deferred acquisition, nested scopes, `AsyncLocal` context flow, and lifecycle interceptors. | Constructor `(IDbConnectionFactory, ILogger?, IEnumerable<IDatabaseDialect>?, IEnumerable<ITransactionLifecycleInterceptor>?)`, `CurrentContext`, `BeginAsync`, `ExecuteAsync` |
| `AutonomousTransactionRunner` | `EricksonLopez.Transaction` | `sealed class : IAutonomousTransactionRunner` | Executes durable side-effects on an isolated physical connection (`RequireNew`) with full timeout enforcement. | `ExecuteAsync` (4 overloads) |
| `DeferredTransactionUnitOfWork` | `EricksonLopez.Transaction` | `sealed class : IDeferredTransactionUnitOfWork, IAsyncDisposable, IDisposable` | Thread-safe scoped unit-of-work coordinator managing deferred ambient or scope-owned transactions. | `CurrentContext`, `OwnedTransaction`, `HasMaterializedTransaction`, `EnsureTransactionAsync`, `CommitOwnedTransactionAsync`, `BeginExplicitTransactionAsync`, `DisposeAsync`, `Dispose` |
| `DelegateDbConnectionFactory` | `EricksonLopez.Transaction` | `sealed class : IDbConnectionFactory` | Lightweight connection factory wrapping sync or async connection delegates with automatic leak cleanup on open failure. | Constructors: `(Func<DbConnection>)`, `(Func<CancellationToken, ValueTask<DbConnection>>)` |
| `TransactionDiagnostics` | `EricksonLopez.Transaction.Diagnostics` | `static class` | OpenTelemetry distributed tracing and metrics provider (`"EricksonLopez.Transaction"`). | `SourceName`, `Version`, `ActivitySource`, `Meter`, `StartActivity`, `RecordStarted`, `RecordCommitted`, `RecordRolledBack`, `RecordFailed`, `RecordSavepointCreated`, `RecordSavepointRolledBack`, `RecordSavepointReleased` |
| `TransactionServiceCollectionExtensions` | `Microsoft.Extensions.DependencyInjection` | `static class` | DI extension methods registering `ITransactionManager`, `IDbConnectionFactory`, `IAutonomousTransactionRunner`, and `IDeferredTransactionUnitOfWork`. | `AddTransaction<TFactory>()`, `AddTransaction(Func<IServiceProvider, IDbConnectionFactory>)`, `AddTransaction(Func<IServiceProvider, CancellationToken, ValueTask<DbConnection>>)`, `AddTransaction(Func<IServiceProvider, DbConnection>)` |

---

## 3. `EricksonLopez.Transaction.Dapper` (Tier 2 — Data Adapter, 1 Type)

**Namespace:** `EricksonLopez.Transaction.Dapper`  
**Assembly:** `EricksonLopez.Transaction.Dapper.dll`  
**Target Frameworks:** `net10.0`  
**Dependencies:** `EricksonLopez.Transaction.Abstractions`, `Dapper`

| Type | Kind | Description | Key Members |
|---|---|---|---|
| `TransactionDapperExtensions` | `static class` | High-performance Dapper extension methods on `ITransactionContext` with automatic deferred materialization and deterministic linked token cleanup. | `AsCommand`, `ExecuteAsync`, `QueryAsync<T>`, `QuerySingleOrDefaultAsync<T>`, `QueryFirstOrDefaultAsync<T>`, `QuerySingleAsync<T>`, `QueryFirstAsync<T>`, `ExecuteScalarAsync<T>`, `QueryMultipleAsync`, `ExecuteReaderAsync` |

---

## 4. `EricksonLopez.Transaction.EntityFrameworkCore` (Tier 2 — Data Adapter, 1 Type)

**Namespace:** `EricksonLopez.Transaction.EntityFrameworkCore`  
**Assembly:** `EricksonLopez.Transaction.EntityFrameworkCore.dll`  
**Target Frameworks:** `net10.0`  
**Dependencies:** `EricksonLopez.Transaction.Abstractions`, `Microsoft.EntityFrameworkCore.Relational`

| Type | Kind | Description | Key Members |
|---|---|---|---|
| `DbContextTransactionExtensions` | `static class` | Async-safe bridge enlisting EF Core `DbContext` into active or deferred `ITransactionContext` boundaries. | `UseTransactionAsync(this DbContext, ITransactionContext, CancellationToken)` |

---

## 5. `EricksonLopez.Transaction.Mediator` (Tier 2 — CQRS Pipeline, 11 Types)

**Namespace:** `EricksonLopez.Transaction.Mediator` (DI extensions in `Microsoft.Extensions.DependencyInjection`)  
**Assembly:** `EricksonLopez.Transaction.Mediator.dll`  
**Target Frameworks:** `net10.0`  
**Dependencies:** `EricksonLopez.Transaction.Abstractions`, `EricksonLopez.Mediator`, `EricksonLopez.Result`, `Microsoft.Extensions.DependencyInjection.Abstractions`

| Type | Kind | Description | Key Members |
|---|---|---|---|
| `ITransactionalCommand` | `interface` | Marker interface designating a non-`ICommand<T>` mediator request as requiring an automatic database transaction. | Marker interface |
| `INonTransactionalCommand` | `interface` | Marker interface opting an `ICommand<T>` out of automatic `TransactionPipelineBehavior` wrapping. | Marker interface |
| `INonAutoTransactionalCommand` | `interface : INonTransactionalCommand` | Semantic marker for commands performing pre-DB I/O/KDF work before opening manual transactions via `IDeferredTransactionUnitOfWork`. | Marker interface |
| `IDeferredTransactionalCommand` | `interface` | Declarative marker enabling `DeferAcquisition = true` for the command's pipeline transaction. | Marker interface |
| `ICommitOnFailureCommand` | `interface` | Marker instructing the pipeline to commit when returning a functional `IResultOutcome` failure (unless `IsRollbackOnly` is set). | Marker interface |
| `IConditionalCommitCommand<TResponse>` | `interface` | Contract evaluating whether a failed functional response should commit or roll back. | `bool ShouldCommit(TResponse response)` |
| `ITransactionalCommandOptions` | `interface` | Reflection-free, Native AOT-safe contract supplying per-command `TransactionOptions` at runtime. | `TransactionOptions TransactionOptions { get; }` |
| `TransactionPipelineOptions` | `sealed class` | Global pipeline configuration options. | `DeferAcquisitionByDefault` |
| `TransactionPipelineBehavior<TRequest, TResponse>` | `sealed class : IPipelineBehavior<TRequest, TResponse>` | Open-generic CQRS pipeline behavior enforcing atomic boundaries, timeouts, enlistments, and outcome policies. | `Handle<TNext>(TRequest, TNext, CancellationToken)`, `IsTransactionalRequest` |
| `TransactionMediatorServiceCollectionExtensions` | `static class` | Idempotent DI registration extensions for `TransactionPipelineBehavior<,>`. | `AddTransactionPipelineBehavior(this IServiceCollection)`, `AddTransactionPipelineBehavior(this IServiceCollection, Action<TransactionPipelineOptions>)` |
| `TransactionalAttribute` | `sealed class : Attribute` | **Passive metadata marker only (`ADR-032`)**. Has **zero runtime effect** in `TransactionPipelineBehavior` to guarantee 100% Native AOT compatibility; implement `ITransactionalCommandOptions` for runtime options. | `IsolationLevel`, `TimeoutSeconds` |

---

## 6. `EricksonLopez.Transaction.Resilience` (Tier 2 — Polly Integration, 1 Type)

**Namespace:** `EricksonLopez.Transaction.Resilience`  
**Assembly:** `EricksonLopez.Transaction.Resilience.dll`  
**Target Frameworks:** `net10.0`  
**Dependencies:** `EricksonLopez.Transaction.Abstractions`, `Polly`

| Type | Kind | Description | Key Members |
|---|---|---|---|
| `PollyTransactionExtensions` | `static class` | Polly v7 (`PolicyBuilder`) and Polly v8 (`PredicateBuilder` / `PredicateBuilder<TResult>`) extensions for explicit idempotent reconciliation of ambiguous commits. | `HandleAmbiguousCommit()`, `HandleAmbiguousCommit(this PolicyBuilder)`, `HandleAmbiguousCommit(this PredicateBuilder)`, `HandleAmbiguousCommit<TResult>(this PredicateBuilder<TResult>)` |

---

## 7. `EricksonLopez.Transaction.Result` (Tier 2 — Functional Monad Adapter, 1 Type)

**Namespace:** `EricksonLopez.Transaction.Result`  
**Assembly:** `EricksonLopez.Transaction.Result.dll`  
**Target Frameworks:** `net10.0`  
**Dependencies:** `EricksonLopez.Transaction.Abstractions`, `EricksonLopez.Result`

| Type | Kind | Description | Key Members |
|---|---|---|---|
| `TransactionResultExtensions` | `static class` | Monadic transaction extensions on `ITransactionManager` triggering automatic rollback on `Result.IsFailure` (respecting `Suppress`, `CommitOnFailure`, and `IsRollbackOnly`). | `ExecuteResultAsync` (4 overloads: contextual & parameterless for `Result` and `Result<TValue>`) |

---

## 8. `EricksonLopez.Transaction.Testing` (Tier 2 — In-Memory Test Doubles, 4 Types)

**Namespace:** `EricksonLopez.Transaction.Testing`  
**Assembly:** `EricksonLopez.Transaction.Testing.dll`  
**Target Frameworks:** `net10.0`  
**Dependencies:** `EricksonLopez.Transaction.Abstractions`

| Type | Kind | Description | Key Members |
|---|---|---|---|
| `FakeTransactionManager` | `sealed class : ITransactionManager` | In-memory transaction manager with thread-safe `AsyncLocal` scope stack, `Suppress` handling, and timeout enforcement. | `StartedTransactions`, `ExceptionToThrowOnCommit`, `CurrentContext`, `BeginAsync`, `ExecuteAsync` (4 overloads) |
| `FakeTransaction` | `sealed class : ITransaction` | State-machine-enforcing in-memory transaction double executing `ITransactionEnlistment` hooks and `IsRollbackOnly` guards. | `TransactionId`, `Context`, `State`, `CommitCount`, `RollbackCount`, `ExceptionToThrowOnCommit`, `ExceptionToThrowOnRollback`, `IsDisposed`, `CommitAsync`, `RollbackAsync`, `CreateSavepointAsync` |
| `FakeTransactionContext` | `sealed class : ITransactionContext` | Thread-safe in-memory transaction execution context recording savepoints and enlistments. | `TransactionId`, `State`, `IsolationLevel`, `CancellationToken`, `Enlistments`, `CreatedSavepoints`, `IsRollbackOnly`, `SetRollbackOnly`, `CreateSavepointAsync`, `Enlist` |
| `FakeAutonomousTransactionRunner` | `sealed class : IAutonomousTransactionRunner` | In-memory autonomous runner delegating to `FakeTransactionManager` with `RequireNew` normalization and timeout enforcement. | `AutonomousTransactions`, `ExecuteAsync` (4 overloads) |

---

## 9. `EricksonLopez.Transaction.Analyzers` (Roslyn Code Analysis, 1 Type)

**Namespace:** `EricksonLopez.Transaction.Analyzers`  
**Assembly:** `EricksonLopez.Transaction.Analyzers.dll` (`analyzers/dotnet/cs`)  
**Target Frameworks:** `netstandard2.0`  
**Dependencies:** `Microsoft.CodeAnalysis.CSharp` (`developmentDependency = true`)

| Type | Kind | Description | Key Members |
|---|---|---|---|
| `ConnectionManipulationAnalyzer` | `class : DiagnosticAnalyzer` | Roslyn diagnostic analyzer enforcing rule `ELT001` against direct lifecycle manipulation (`Close`, `CloseAsync`, `Open`, `OpenAsync`, `Dispose`, `DisposeAsync`, `BeginTransaction*`, `ChangeDatabase*`, `Commit*`, `Rollback*`) on `ITransactionContext` / `IDeferredTransactionContext` connections and transactions, including null-conditional (`?.`), local aliases, and `using` declarations. | `DiagnosticId = "ELT001"`, `SupportedDiagnostics`, `Initialize` |

---

## 10. Relational Dialect Provider Packages (Tier 2 — 6 Packages, 20 Types)

All 6 provider `*ErrorClassifier.IsTransient` implementations strictly return `false` whenever `TransactionCommitException { IsAmbiguous: true }` or `TransactionPostCommitException` appears anywhere in the exception or `AggregateException` chain, preventing blind duplicate retries on uncertain commits. All 6 `Add*Transaction` DI extensions register the symmetric 4-service graph (`IDbConnectionFactory`, `ITransactionManager`, `IAutonomousTransactionRunner`, `IDeferredTransactionUnitOfWork`).

### PostgreSQL (`EricksonLopez.Transaction.PostgreSql` — 5 Types)
- `PostgreSqlConnectionFactory`: `IDbConnectionFactory` (`IAsyncDisposable`, `IDisposable`) backed by `NpgsqlDataSource`, supporting `(NpgsqlDataSource)` and `(string)` constructors.
- `PostgreSqlErrorClassifier`: Classifies SQLSTATE `40001` (Serialization), `40P01` (Deadlock), `25P02` (Aborted transaction), `55P03` (Lock not available), `53300` (Too many connections), `57014` (Query canceled), `57P01`–`57P03`, `08006`, and Class `08*` connection exceptions.
- `PostgreSqlTransactionManager`: `TransactionManager` specialization applying `PostgreSqlTransactionOptions` (`DeferAcquisitionByDefault`, `DefaultIsolationLevel`, `DefaultTimeout`).
- `PostgreSqlTransactionOptions`: Provider options (`DeferAcquisitionByDefault`, `DefaultIsolationLevel`, `DefaultTimeout`).
- `PostgreSqlTransactionExtensions`: `AddPostgreSqlTransaction` (4 overloads: `(string)`, `(string, Action<PostgreSqlTransactionOptions>?)`, `(NpgsqlDataSource)`, `(NpgsqlDataSource, Action<PostgreSqlTransactionOptions>?)`).

### Microsoft SQL Server (`EricksonLopez.Transaction.SqlServer` — 3 Types)
- `SqlServerConnectionFactory`: `IDbConnectionFactory` using `Microsoft.Data.SqlClient.SqlConnection`.
- `SqlServerErrorClassifier`: Classifies Error `1205` (Deadlock), `1222` (Lock request timeout), `3960`/`3961` (Snapshot conflict), `-2` (Timeout), and Azure SQL transient codes (`4060`, `40197`, `40501`, `40613`, `49918`–`49920`).
- `SqlServerTransactionExtensions`: `AddSqlServerTransaction(connectionString)`.

### MySQL (`EricksonLopez.Transaction.MySql` — 3 Types)
- `MySqlConnectionFactory`: `IDbConnectionFactory` using `MySqlConnector.MySqlConnection`.
- `MySqlErrorClassifier`: Classifies Error `1213` (Deadlock), `1205` (Lock wait timeout), `1053` (`ER_SERVER_SHUTDOWN`), `2003` (`CR_CONN_HOST_ERROR`), `2013` (`CR_SERVER_LOST`), and `MySqlException.IsTransient`.
- `MySqlTransactionExtensions`: `AddMySqlTransaction(connectionString)`.

### MariaDB (`EricksonLopez.Transaction.MariaDb` — 3 Types)
- `MariaDbConnectionFactory`: `IDbConnectionFactory` using `MySqlConnector.MySqlConnection`.
- `MariaDbErrorClassifier`: Classifies Error `1213` (Deadlock), `1205` (Lock wait timeout), `1053` (`ER_SERVER_SHUTDOWN`), `2003` (`CR_CONN_HOST_ERROR`), `2013` (`CR_SERVER_LOST`), and `MySqlException.IsTransient`.
- `MariaDbTransactionExtensions`: `AddMariaDbTransaction(connectionString)`.

### Oracle Database (`EricksonLopez.Transaction.Oracle` — 3 Types)
- `OracleConnectionFactory`: `IDbConnectionFactory` using `Oracle.ManagedDataAccess.Client.OracleConnection`.
- `OracleErrorClassifier`: Classifies `ORA-00060` (Deadlock), `ORA-08177` (Serialization failure), `ORA-30006` (Resource busy WAIT timeout), `12541`, `12543`, `12170`, `12571`, `3113`, `3114`.
- `OracleTransactionExtensions`: `AddOracleTransaction(connectionString)`.

### SQLite (`EricksonLopez.Transaction.Sqlite` — 3 Types)
- `SqliteConnectionFactory`: `IDbConnectionFactory` using `Microsoft.Data.Sqlite.SqliteConnection`.
- `SqliteErrorClassifier`: Classifies `SQLITE_BUSY (5)` and `SQLITE_LOCKED (6)`.
- `SqliteTransactionExtensions`: `AddSqliteTransaction(connectionString)`.

> For the exhaustive 9-column member-level AST inventory, see [`docs/showcase/api-inventory.md`](showcase/api-inventory.md).
