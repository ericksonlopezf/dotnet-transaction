# Roslyn Analyzers Reference (`EricksonLopez.Transaction.Analyzers`)

The `EricksonLopez.Transaction.Analyzers` package targets `.NET Standard 2.0` (`netstandard2.0`) and runs at compile time in C# / Roslyn builds to prevent unsafe manual lifecycle manipulation of transaction-owned ADO.NET primitives.

---

### ELT001

**Direct manipulation of context-managed `DbConnection` or `DbTransaction`**

| Property | Value |
|---|---|
| **Rule ID** | `ELT001` |
| **Category** | `Usage` |
| **Default Severity** | `Error` (`DiagnosticSeverity.Error`) |
| **Enabled by Default** | `true` |
| **Package** | `EricksonLopez.Transaction.Analyzers` (`netstandard2.0`) |
| **Source** | `ConnectionManipulationAnalyzer` |

### Cause

Consumer code calls lifecycle methods (`Open`, `OpenAsync`, `Close`, `CloseAsync`, `Dispose`, `DisposeAsync`, `ChangeDatabase`, `ChangeDatabaseAsync`, `BeginTransaction`, `BeginTransactionAsync`, `Commit`, `CommitAsync`, `Rollback`, `RollbackAsync`) directly on `ITransactionContext.Connection` / `ITransactionContext.Transaction` (or `IDeferredTransactionContext.ActiveConnection` / `IDeferredTransactionContext.ActiveTransaction`), or wraps those properties in a `using` / `await using` block.

### Why This Is Prohibited

`TransactionManager` and `PostgreSqlTransactionManager` own the physical connection, transaction state machine (`TransactionState`), savepoints, enlistments (`BeforeCommitAsync` / `AfterCommitAsync` / `AfterRollbackAsync`), and OpenTelemetry diagnostics. Manipulating the underlying ADO.NET objects directly bypasses those invariants, corrupts rollback/enlistment guarantees, and causes premature connection disposal or connection pool poisoning.

### Violation Example (`ELT001` Error)

```csharp
await txManager.ExecuteAsync(async ctx =>
{
    // ❌ ELT001: Do not manually commit or dispose context-managed Connection/Transaction
    await ctx.Transaction.CommitAsync();
});
```

### How to Fix

Let `TransactionManager` / `ITransaction.CommitAsync()` / `DeferredTransactionUnitOfWork` manage connection opening, commit, rollback, and disposal, or enlist via `ITransactionContext.Enlist(ITransactionEnlistment)` and `ITransactionContext.SetRollbackOnly(string)`:

```csharp
await txManager.ExecuteAsync(async ctx =>
{
    // ✅ Compliant: pass Connection/Transaction to Dapper or DbCommand without altering lifecycle
    await ctx.Connection.ExecuteAsync(
        ctx.AsCommand("INSERT INTO orders (id) VALUES (@Id)", new { Id = orderId }));
});
```
