// Copyright © Erickson Lopez. MIT License.
using System;

namespace EricksonLopez.Transaction.PostgreSql;

/// <summary>
/// Configuration options governing default transaction behavior for <see cref="PostgreSqlTransactionManager"/>.
/// </summary>
public sealed class PostgreSqlTransactionOptions
{
    /// <summary>
    /// Gets or sets a value indicating whether physical <c>NpgsqlConnection</c> checkout and <c>BEGIN TRANSACTION</c>
    /// acquisition are deferred by default until the first SQL command or savepoint executes.
    /// Defaults to <see langword="false"/>.
    /// </summary>
    public bool DeferAcquisitionByDefault { get; set; }

    /// <summary>
    /// Gets or sets the default PostgreSQL transaction isolation level applied when callers pass <see langword="null"/> options.
    /// Defaults to <see cref="TransactionIsolationLevel.ReadCommitted"/>.
    /// </summary>
    public TransactionIsolationLevel DefaultIsolationLevel { get; set; } = TransactionIsolationLevel.ReadCommitted;

    /// <summary>
    /// Gets or sets the optional default transaction timeout applied when callers pass <see langword="null"/> options.
    /// </summary>
    /// <value>A <see cref="TimeSpan"/> overriding the default transaction timeout, or <see langword="null"/> to use the provider default. The default value is <see langword="null"/>.</value>
    public TimeSpan? DefaultTimeout { get; set; }
}
