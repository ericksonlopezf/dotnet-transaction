// Copyright © Erickson Lopez. MIT License.
using System.Threading;
using System.Threading.Tasks;

namespace EricksonLopez.Transaction;

/// <summary>
/// Defines a contract for explicit control over deferred unit-of-work transaction materialization so handlers can complete
/// external I/O or CPU-intensive pre-flight work before checking out a pooled database connection.
/// </summary>
public interface IDeferredTransactionUnitOfWork
{
    /// <summary>
    /// Gets a value indicating whether an ambient transaction exists and has physically materialized a database connection and transaction.
    /// </summary>
    bool HasMaterializedTransaction { get; }

    /// <summary>
    /// Gets the current ambient transaction context, or <see langword="null"/> if no ambient scope is active.
    /// </summary>
    ITransactionContext? CurrentContext { get; }

    /// <summary>
    /// Materializes the current deferred ambient transaction asynchronously if one is active, or begins a new
    /// physical transaction when no ambient scope is active.
    /// </summary>
    /// <param name="cancellationToken">A token that can be used to cancel the asynchronous operation.</param>
    /// <returns>A <see cref="ValueTask{TResult}"/> representing the asynchronous (or synchronously completed) operation. The result contains the materialized active <see cref="ITransactionContext"/>.</returns>
    ValueTask<ITransactionContext> EnsureTransactionAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Explicitly begins a new <see cref="ITransaction"/> scope (for example, inside an <c>INonAutoTransactionalCommand</c>
    /// handler after external HTTP calls or KDF hashing complete).
    /// </summary>
    /// <param name="options">Optional transaction configuration options.</param>
    /// <param name="cancellationToken">A token that can be used to cancel the asynchronous operation.</param>
    /// <returns>A task representing the newly opened <see cref="ITransaction"/>.</returns>
    Task<ITransaction> BeginExplicitTransactionAsync(
        TransactionOptions? options = null,
        CancellationToken cancellationToken = default);
}
