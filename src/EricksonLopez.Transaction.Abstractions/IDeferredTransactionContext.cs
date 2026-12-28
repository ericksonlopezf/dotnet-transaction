// Copyright © Erickson Lopez. MIT License.
using System.Data.Common;
using System.Threading;
using System.Threading.Tasks;

namespace EricksonLopez.Transaction;

/// <summary>
/// Extends <see cref="ITransactionContext"/> with non-materializing inspection members and explicit asynchronous
/// connection/transaction materialization for lazy transaction acquisition (<see cref="TransactionOptions.DeferAcquisition"/>).
/// </summary>
public interface IDeferredTransactionContext : ITransactionContext
{
    /// <summary>
    /// Gets a value indicating whether the underlying physical <see cref="DbConnection"/> and <see cref="DbTransaction"/>
    /// have been opened and started. Accessing this property never triggers connection acquisition.
    /// </summary>
    bool IsMaterialized { get; }

    /// <summary>
    /// Gets the underlying materialized <see cref="DbConnection"/> if already opened, or <see langword="null"/>
    /// while deferred. Accessing this property never triggers connection acquisition.
    /// </summary>
    DbConnection? ActiveConnection { get; }

    /// <summary>
    /// Gets the underlying materialized <see cref="DbTransaction"/> if already started, or <see langword="null"/>
    /// while deferred. Accessing this property never triggers connection acquisition.
    /// </summary>
    DbTransaction? ActiveTransaction { get; }

    /// <summary>
    /// Asynchronously opens the underlying physical database connection, begins the database transaction,
    /// and invokes any registered <see cref="ITransactionLifecycleInterceptor"/> instances if not already materialized.
    /// </summary>
    /// <param name="cancellationToken">A token that can be used to cancel the asynchronous operation.</param>
    /// <returns>A <see cref="ValueTask"/> representing the asynchronous (or synchronously completed) materialization operation.</returns>
    ValueTask EnsureMaterializedAsync(CancellationToken cancellationToken = default);
}
