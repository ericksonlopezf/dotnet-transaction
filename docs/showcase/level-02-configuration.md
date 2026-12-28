# Level 02: Complete Configuration & TransactionOptions

> **Level:** 02 | **Category:** Configuration | **Executable Reference:** [`Level2_Configuration.cs`](../../samples/Showcase/Levels/Level2_Configuration.cs)

---

## 1. Overview & `TransactionOptions` Record

[`TransactionOptions`](../../src/EricksonLopez.Transaction.Abstractions/TransactionOptions.cs) is an immutable record that governs the execution characteristics of a transaction:
- **IsolationLevel**: [`TransactionIsolationLevel`](../../src/EricksonLopez.Transaction.Abstractions/TransactionIsolationLevel.cs) (`ReadCommitted`, `RepeatableRead`, `Serializable`, `Snapshot`, `ReadUncommitted`).
- **Timeout**: Optional `TimeSpan?` enforcing strict execution lifetime limits.
- **ReadOnly**: Boolean flag signaling read-only intent for database engine query optimizations.
- **NestedBehavior**: [`NestedTransactionBehavior`](../../src/EricksonLopez.Transaction.Abstractions/NestedTransactionBehavior.cs) (`UseSavepoint`, `RequireNew`, `Suppress`, `JoinExisting`).
- **TransactionName**: Optional descriptor for debugging and OpenTelemetry spans.
- **SanitizeTelemetryMetadata**: Redacts `transaction.id` and `transaction.name` span tags (`[REDACTED]`).
- **OwnsConnection**: Controls whether `DbConnection` is disposed when the scope ends (defaults to `true`).
- **DeferAcquisition**: Delays physical connection checkout and `BEGIN` until first SQL, savepoint, or materialization (`ADR-034`).
- **CommitOnFailure**: Commits functional failures when not rollback-only (`ADR-037`).

---

## 2. Configuration Presets & Helper Methods

```csharp
// Standard default (ReadCommitted, UseSavepoint)
TransactionOptions defaultOpts = TransactionOptions.Default;

// Strict serializable isolation
TransactionOptions serializableOpts = TransactionOptions.Serializable;

// Read-only execution
TransactionOptions readOnlyOpts = TransactionOptions.ReadOnlyMode;

// Deferred connection acquisition
TransactionOptions deferredOpts = TransactionOptions.Deferred;

// Independent autonomous connection
TransactionOptions autonomousOpts = TransactionOptions.Autonomous;

// Custom timeout helper
TransactionOptions timeoutOpts = TransactionOptions.WithTimeout(TimeSpan.FromSeconds(5));
```

---

## 3. Custom Options Configuration

```csharp
var customOptions = new TransactionOptions
{
    IsolationLevel = TransactionIsolationLevel.Serializable,
    Timeout = TimeSpan.FromSeconds(10),
    ReadOnly = false,
    NestedBehavior = NestedTransactionBehavior.UseSavepoint,
    TransactionName = "OrderProcessingPipeline",
    SanitizeTelemetryMetadata = true,
    OwnsConnection = true,
    DeferAcquisition = false,
    CommitOnFailure = false
};

// Native AOT source-generated serialization via ShowcaseJsonContext
string snapshotJson = JsonSerializer.Serialize(
    new TransactionOptionsSnapshot(
        customOptions.IsolationLevel.ToString(),
        customOptions.NestedBehavior.ToString(),
        customOptions.ReadOnly,
        customOptions.DeferAcquisition,
        customOptions.OwnsConnection,
        customOptions.CommitOnFailure,
        customOptions.SanitizeTelemetryMetadata,
        customOptions.Timeout?.TotalMilliseconds),
    ShowcaseJsonContext.Default.TransactionOptionsSnapshot);

await txManager.ExecuteAsync(async context =>
{
    await context.ExecuteAsync(
        "UPDATE products SET stock = stock - 1 WHERE id = @Id;",
        new { Id = "p1" },
        cancellationToken: context.CancellationToken);
}, customOptions, cancellationToken);
```

---

## 4. Isolation Level Anomaly Prevention Matrix

| Isolation Level | Dirty Read | Non-Repeatable Read | Phantom Read | Serialization Conflict |
|---|---|---|---|---|
| `ReadUncommitted` | Allowed | Allowed | Allowed | Allowed |
| `ReadCommitted` | Prevented | Allowed | Allowed | Allowed |
| `RepeatableRead` | Prevented | Prevented | Allowed (PG) | Allowed |
| `Serializable` | Prevented | Prevented | Prevented | Prevented (Throws 40001 / 1205) |
| `Snapshot` | Prevented | Prevented | Prevented | MVCC Row Versioning |
