// Copyright © Erickson Lopez. MIT License.
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using EricksonLopez.Transaction.Exceptions;

namespace EricksonLopez.Transaction.Testing;

/// <summary>
/// Provides an in-memory test double of <see cref="ITransaction"/> for tracking commit/rollback calls and injecting failures.
/// </summary>
/// <remarks>
/// <see cref="CommitCount"/> and <see cref="RollbackCount"/> enable assertions on how many times each
/// lifecycle operation was invoked. The <see cref="ExceptionToThrowOnCommit"/> and
/// <see cref="ExceptionToThrowOnRollback"/> properties allow tests to simulate provider-level failures.
/// Disposing without committing automatically transitions the context to <see cref="TransactionState.RolledBack"/>.
/// </remarks>
public sealed class FakeTransaction : ITransaction
{
    private readonly FakeTransactionContext _context;
    private readonly Action? _onDisposed;
    private readonly bool _isSuppressed;
    private int _commitCount;
    private int _rollbackCount;
    private int _disposed;

    /// <summary>
    /// Initializes a new instance of the <see cref="FakeTransaction"/> class with an optional test context.
    /// </summary>
    /// <param name="context">The test transaction context to use, or <see langword="null"/> to create a new context.</param>
    /// <param name="onDisposed">An optional callback invoked when the fake transaction is disposed.</param>
    public FakeTransaction(FakeTransactionContext? context = null, Action? onDisposed = null)
        : this(context, onDisposed, isSuppressed: false)
    {
    }

    internal FakeTransaction(FakeTransactionContext? context, Action? onDisposed, bool isSuppressed)
    {
        _context = context ?? new FakeTransactionContext();
        _onDisposed = onDisposed;
        _isSuppressed = isSuppressed;
        TransactionId = _context.TransactionId;
    }

    /// <inheritdoc/>
    public Guid TransactionId { get; }

    /// <inheritdoc/>
    public ITransactionContext Context => _isSuppressed
        ? throw new InvalidOperationException("A suppressed transaction scope does not provide an active ITransactionContext.")
        : _context;

    /// <inheritdoc/>
    public TransactionState State => _context.State;

    /// <summary>
    /// Gets the number of times <see cref="CommitAsync"/> was invoked.
    /// </summary>
    public int CommitCount => Volatile.Read(ref _commitCount);

    /// <summary>
    /// Gets the number of times <see cref="RollbackAsync"/> was invoked.
    /// </summary>
    public int RollbackCount => Volatile.Read(ref _rollbackCount);

    /// <summary>
    /// Gets a value indicating whether this transaction has been disposed.
    /// </summary>
    public bool IsDisposed => Volatile.Read(ref _disposed) == 1;

    /// <summary>
    /// Gets or sets the optional exception to throw when <see cref="CommitAsync"/> is called.
    /// </summary>
    public Exception? ExceptionToThrowOnCommit { get; set; }

    /// <summary>
    /// Gets or sets the optional exception to throw when <see cref="RollbackAsync"/> is called.
    /// </summary>
    public Exception? ExceptionToThrowOnRollback { get; set; }

    /// <inheritdoc/>
    public async Task CommitAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(IsDisposed, this);

        if (_context.IsRollbackOnly)
        {
            Interlocked.Increment(ref _rollbackCount);
            _context.State = TransactionState.RolledBack;
            await ExecuteAfterRollbackHooksAsync(cancellationToken).ConfigureAwait(false);
            throw CreateRollbackOnlyCommitException();
        }

        if (_context.State != TransactionState.Active)
        {
            throw new TransactionStateException(_context.State, "Commit");
        }

        IReadOnlyList<ITransactionEnlistment> hooks = _context.Enlistments;
        foreach (ITransactionEnlistment hook in hooks)
        {
            await hook.BeforeCommitAsync(_context, cancellationToken).ConfigureAwait(false);
        }

        if (_context.IsRollbackOnly)
        {
            Interlocked.Increment(ref _rollbackCount);
            _context.State = TransactionState.RolledBack;
            await ExecuteAfterRollbackHooksAsync(cancellationToken).ConfigureAwait(false);
            throw CreateRollbackOnlyCommitException();
        }

        Interlocked.Increment(ref _commitCount);
        if (ExceptionToThrowOnCommit is not null)
        {
            _context.State = TransactionState.Failed;
            await ExecuteOnExceptionHooksAsync(ExceptionToThrowOnCommit).ConfigureAwait(false);
            throw ExceptionToThrowOnCommit;
        }

        _context.State = TransactionState.Committed;

        try
        {
            foreach (ITransactionEnlistment hook in _context.Enlistments)
            {
                await hook.AfterCommitAsync(_context, cancellationToken).ConfigureAwait(false);
            }
        }
        catch (Exception hookEx)
        {
            await ExecuteOnExceptionHooksAsync(hookEx).ConfigureAwait(false);
            throw new TransactionPostCommitException(
                $"The transaction '{TransactionId}' was committed, but one or more post-commit hooks failed.",
                hookEx);
        }
    }

    /// <inheritdoc/>
    public async Task RollbackAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(IsDisposed, this);

        if (_context.State is TransactionState.RolledBack or TransactionState.Disposed)
        {
            return;
        }

        if (_context.State == TransactionState.Committed)
        {
            throw new TransactionStateException(TransactionState.Committed, "Rollback");
        }

        Interlocked.Increment(ref _rollbackCount);
        if (ExceptionToThrowOnRollback is not null)
        {
            _context.State = TransactionState.Failed;
            await ExecuteOnExceptionHooksAsync(ExceptionToThrowOnRollback).ConfigureAwait(false);
            throw ExceptionToThrowOnRollback;
        }

        _context.State = TransactionState.RolledBack;
        await ExecuteAfterRollbackHooksAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc/>
    public Task<ISavepoint> CreateSavepointAsync(string name, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(IsDisposed, this);
        if (_isSuppressed)
        {
            return Task.FromException<ISavepoint>(new InvalidOperationException("Cannot create savepoints on a suppressed transaction scope."));
        }

        if (_context.State != TransactionState.Active)
        {
            return Task.FromException<ISavepoint>(new TransactionStateException(_context.State, "CreateSavepoint"));
        }

        return _context.CreateSavepointAsync(name, cancellationToken);
    }

    private TransactionCommitException CreateRollbackOnlyCommitException()
    {
        string? reason = _context.RollbackOnlyReason;
        string suffix = string.IsNullOrWhiteSpace(reason) ? string.Empty : $" Reason: {reason}";
        return new TransactionCommitException(
            $"Transaction '{TransactionId}' cannot be committed because it was marked rollback-only.{suffix}",
            isAmbiguous: false);
    }

    /// <summary>
    /// Asynchronously disposes the fake transaction, rolling back any still-active non-suppressed transaction state and executing registered rollback enlistments.
    /// </summary>
    /// <remarks>
    /// Calling this method multiple times is safe and idempotent; subsequent calls return <see cref="ValueTask.CompletedTask"/> immediately.
    /// </remarks>
    /// <returns>A <see cref="ValueTask"/> representing the asynchronous (or synchronously completed) disposal operation.</returns>
    public ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 1)
        {
            return ValueTask.CompletedTask;
        }

        _onDisposed?.Invoke();

        if (_context.State == TransactionState.Active)
        {
            if (_isSuppressed)
            {
                _context.State = TransactionState.Disposed;
                return ValueTask.CompletedTask;
            }

            _context.State = TransactionState.RolledBack;
            return new ValueTask(ExecuteAfterRollbackHooksAsync(CancellationToken.None));
        }

        if (_context.State != TransactionState.Committed && _context.State != TransactionState.RolledBack)
        {
            _context.State = TransactionState.Disposed;
        }

        return ValueTask.CompletedTask;
    }

    private async Task ExecuteAfterRollbackHooksAsync(CancellationToken cancellationToken)
    {
        foreach (ITransactionEnlistment hook in _context.Enlistments)
        {
            try
            {
                await hook.AfterRollbackAsync(_context, cancellationToken).ConfigureAwait(false);
            }
            catch
            {
                // Suppress secondary hook failures on rollback
            }
        }
    }

    private async Task ExecuteOnExceptionHooksAsync(Exception exception)
    {
        foreach (ITransactionEnlistment hook in _context.Enlistments)
        {
            try
            {
                await hook.OnExceptionAsync(_context, exception, CancellationToken.None).ConfigureAwait(false);
            }
            catch
            {
                // Suppress secondary hook failures on exception notification
            }
        }
    }
}
