// Copyright © Erickson Lopez. MIT License.
using System;
using System.Threading;
using System.Threading.Tasks;

namespace EricksonLopez.Transaction;

/// <summary>
/// Scoped unit-of-work coordinator for inspecting and explicitly materializing deferred ambient transactions.
/// </summary>
public sealed class DeferredTransactionUnitOfWork : IDeferredTransactionUnitOfWork, IAsyncDisposable, IDisposable
{
    private readonly ITransactionManager _transactionManager;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private ITransaction? _scopeOwnedTransaction;
    private int _disposed;

    /// <summary>
    /// Creates a scoped deferred unit-of-work bound to <paramref name="transactionManager"/>.
    /// </summary>
    /// <param name="transactionManager">Coordinator used to observe ambient contexts or materialize a scope-owned transaction; must not be <see langword="null"/>.</param>
    /// <exception cref="ArgumentNullException"><paramref name="transactionManager"/> is <see langword="null"/>.</exception>
    public DeferredTransactionUnitOfWork(ITransactionManager transactionManager)
    {
        _transactionManager = transactionManager ?? throw new ArgumentNullException(nameof(transactionManager));
    }

    /// <inheritdoc />
    public ITransactionContext? CurrentContext =>
        _transactionManager.CurrentContext ??
        (Volatile.Read(ref _scopeOwnedTransaction) is { State: TransactionState.Active } owned ? owned.Context : null);

    /// <summary>
    /// Gets the scope-owned <see cref="ITransaction"/> created when <see cref="EnsureTransactionAsync"/> was invoked
    /// without a pre-existing ambient transaction, or <see langword="null"/> if none is owned by this unit of work.
    /// </summary>
    public ITransaction? OwnedTransaction => Volatile.Read(ref _scopeOwnedTransaction);

    /// <inheritdoc />
    public bool HasMaterializedTransaction => CurrentContext switch
    {
        null => false,
        IDeferredTransactionContext deferred => deferred.IsMaterialized,
        _ => true
    };

    /// <inheritdoc />
    public async ValueTask<ITransactionContext> EnsureTransactionAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) == 1, this);

        ITransactionContext? current = _transactionManager.CurrentContext;
        if (current is IDeferredTransactionContext deferred)
        {
            await deferred.EnsureMaterializedAsync(cancellationToken).ConfigureAwait(false);
            return deferred;
        }

        if (current is not null)
        {
            return current;
        }

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) == 1, this);

            current = _transactionManager.CurrentContext;
            if (current is IDeferredTransactionContext recheckedDeferred)
            {
                await recheckedDeferred.EnsureMaterializedAsync(cancellationToken).ConfigureAwait(false);
                return recheckedDeferred;
            }

            if (current is not null)
            {
                return current;
            }

            if (_scopeOwnedTransaction is not null && _scopeOwnedTransaction.State == TransactionState.Active)
            {
                return _scopeOwnedTransaction.Context;
            }

            ITransaction created = await _transactionManager
                .BeginAsync(TransactionOptions.Default, cancellationToken)
                .ConfigureAwait(false);

            Volatile.Write(ref _scopeOwnedTransaction, created);
            return created.Context;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// Commits and disposes the scope-owned transaction opened by <see cref="EnsureTransactionAsync"/> when no outer
    /// ambient transaction existed. If no transaction is owned by this unit of work, completes without side effects.
    /// </summary>
    /// <param name="cancellationToken">A token that can be used to cancel the asynchronous commit.</param>
    /// <returns>A task representing the asynchronous commit operation.</returns>
    public async Task CommitOwnedTransactionAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) == 1, this);

        ITransaction? owned = Interlocked.Exchange(ref _scopeOwnedTransaction, null);
        if (owned is null)
        {
            return;
        }

        try
        {
            await owned.CommitAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            await owned.DisposeAsync().ConfigureAwait(false);
        }
    }

    /// <inheritdoc />
    public Task<ITransaction> BeginExplicitTransactionAsync(
        TransactionOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) == 1, this);

        if (options is null)
        {
            ITransaction? existingOwned = Volatile.Read(ref _scopeOwnedTransaction);
            ITransactionContext? managerAmbient = _transactionManager.CurrentContext;
            if (existingOwned is { State: TransactionState.Active } &&
                (managerAmbient is null || ReferenceEquals(managerAmbient, existingOwned.Context)) &&
                Interlocked.CompareExchange(ref _scopeOwnedTransaction, null, existingOwned) == existingOwned)
            {
                return Task.FromResult(existingOwned);
            }
        }

        TransactionOptions effective = (options ?? TransactionOptions.Default) with { DeferAcquisition = false };
        return _transactionManager.BeginAsync(effective, cancellationToken);
    }

    /// <summary>
    /// Asynchronously marks the unit of work as disposed and disposes any unclaimed scope-owned <see cref="ITransaction"/>.
    /// </summary>
    /// <remarks>
    /// Calling this method multiple times is safe and idempotent; any uncommitted scope-owned transaction is rolled back and released at most once.
    /// </remarks>
    /// <returns>A <see cref="ValueTask"/> representing the asynchronous (or synchronously completed) disposal operation.</returns>
    public async ValueTask DisposeAsync()
    {
        Volatile.Write(ref _disposed, 1);
        ITransaction? owned = Interlocked.Exchange(ref _scopeOwnedTransaction, null);
        if (owned is not null)
        {
            await owned.DisposeAsync().ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Synchronously marks the unit of work as disposed and releases any unclaimed scope-owned <see cref="ITransaction"/>.
    /// </summary>
    /// <remarks>
    /// Calling this method multiple times is safe and idempotent. Prefer <see cref="DisposeAsync"/> in asynchronous workflows to avoid blocking.
    /// </remarks>
    public void Dispose()
    {
        Volatile.Write(ref _disposed, 1);
        ITransaction? owned = Interlocked.Exchange(ref _scopeOwnedTransaction, null);
        if (owned is null)
        {
            return;
        }

        if (SynchronizationContext.Current is null)
        {
            owned.DisposeAsync().AsTask().GetAwaiter().GetResult();
        }
        else
        {
            Task.Run(() => owned.DisposeAsync().AsTask()).GetAwaiter().GetResult();
        }
    }
}
