// Copyright © Erickson Lopez. MIT License.
using System;
using System.Threading;
using System.Threading.Tasks;

namespace EricksonLopez.Transaction.Internal;

/// <summary>
/// Represents a nested transaction scope adapter that participates in an existing active transaction without creating savepoints.
/// </summary>
internal sealed class JoinExistingTransactionScope : ITransaction
{
    private readonly ITransactionContext _parentContext;
    private readonly TransactionStateMachine _stateMachine;
    private int _disposed;

    public JoinExistingTransactionScope(ITransactionContext parentContext)
    {
        _parentContext = parentContext ?? throw new ArgumentNullException(nameof(parentContext));
        _stateMachine = new TransactionStateMachine(TransactionState.Active);
        TransactionId = parentContext.TransactionId;
    }

    /// <inheritdoc/>
    public Guid TransactionId { get; }

    /// <inheritdoc/>
    public ITransactionContext Context => _parentContext;

    /// <inheritdoc/>
    public TransactionState State => _stateMachine.CurrentState;

    /// <inheritdoc/>
    public Task CommitAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) == 1, this);
        _stateMachine.TransitionToCommitted();
        return Task.CompletedTask;
    }

    /// <inheritdoc/>
    public Task RollbackAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) == 1, this);
        _stateMachine.TransitionToRolledBack();
        _parentContext.SetRollbackOnly("Inner JoinExisting scope rolled back.");
        return Task.CompletedTask;
    }

    /// <inheritdoc/>
    public Task<ISavepoint> CreateSavepointAsync(string name, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) == 1, this);
        return _parentContext.CreateSavepointAsync(name, cancellationToken);
    }

    /// <inheritdoc/>
    public ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 1)
        {
            return ValueTask.CompletedTask;
        }

        if (_stateMachine.CurrentState == TransactionState.Active)
        {
            _parentContext.SetRollbackOnly("Inner JoinExisting scope disposed without committing.");
            _stateMachine.TransitionToDisposed();
        }

        return ValueTask.CompletedTask;
    }
}
