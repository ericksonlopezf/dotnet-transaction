// Copyright © Erickson Lopez. MIT License.
using System;
using System.Threading;
using System.Threading.Tasks;

namespace EricksonLopez.Transaction.Internal;

/// <summary>
/// Represents a nested transaction scope adapter that executes non-transactionally, suppressing any ambient transaction context.
/// </summary>
internal sealed class SuppressedTransactionScope : ITransaction
{
    private readonly ITransactionContext? _previousContext;
    private readonly AsyncLocal<ITransactionContext?>? _ambientContextHolder;
    private readonly TransactionStateMachine _stateMachine;
    private readonly Action? _onDisposed;
    private readonly bool _previousSuppressed;
    private readonly bool _previousManagedSuppressed;
    private readonly bool _isUnmanaged;
    private int _disposed;

    public SuppressedTransactionScope(
        ITransactionContext? previousContext,
        AsyncLocal<ITransactionContext?> ambientContextHolder,
        Action? onDisposed = null)
    {
        _previousContext = previousContext;
        _ambientContextHolder = ambientContextHolder ?? throw new ArgumentNullException(nameof(ambientContextHolder));
        _onDisposed = onDisposed;
        _isUnmanaged = true;
        _stateMachine = new TransactionStateMachine(TransactionState.Active);
        TransactionId = Guid.NewGuid();

        _previousSuppressed = TransactionManager.IsSuppressedHolder.Value;
        _previousManagedSuppressed = TransactionManager.IsManagedSuppressedHolder.Value;
        TransactionManager.IsSuppressedHolder.Value = true;
        TransactionManager.IsManagedSuppressedHolder.Value = false;
        _ambientContextHolder.Value = null;
    }

    internal SuppressedTransactionScope(Action onDisposed)
    {
        _onDisposed = onDisposed;
        _isUnmanaged = false;
        _stateMachine = new TransactionStateMachine(TransactionState.Active);
        TransactionId = Guid.NewGuid();

        _previousSuppressed = TransactionManager.IsSuppressedHolder.Value;
        _previousManagedSuppressed = TransactionManager.IsManagedSuppressedHolder.Value;
        TransactionManager.IsSuppressedHolder.Value = true;
        TransactionManager.IsManagedSuppressedHolder.Value = true;
    }

    /// <inheritdoc/>
    public Guid TransactionId { get; }

    /// <inheritdoc/>
    public ITransactionContext Context => throw new InvalidOperationException("A suppressed transaction scope does not provide an active ITransactionContext.");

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
        return Task.CompletedTask;
    }

    /// <inheritdoc/>
    public Task<ISavepoint> CreateSavepointAsync(string name, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) == 1, this);
        return Task.FromException<ISavepoint>(new InvalidOperationException("Cannot create savepoints on a suppressed transaction scope."));
    }

    /// <inheritdoc/>
    public ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 1)
        {
            return ValueTask.CompletedTask;
        }

        TransactionManager.IsSuppressedHolder.Value = _previousSuppressed;
        TransactionManager.IsManagedSuppressedHolder.Value = _previousManagedSuppressed;
        if (_isUnmanaged)
        {
            _ambientContextHolder!.Value = _previousContext;
        }

        _onDisposed?.Invoke();

        if (_stateMachine.CurrentState == TransactionState.Active)
        {
            _stateMachine.TransitionToDisposed();
        }

        return ValueTask.CompletedTask;
    }
}
