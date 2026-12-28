// Copyright © Erickson Lopez. MIT License.
using System;
using System.Collections.Generic;
using System.Data.Common;
using System.Threading;
using System.Threading.Tasks;

namespace EricksonLopez.Transaction.Internal;

/// <summary>
/// Represents the default implementation of <see cref="ITransactionContext"/>.
/// </summary>
internal sealed class TransactionContext : IInternalTransactionContext
{
    private readonly List<ITransactionEnlistment> _enlistments = new();
    private readonly TransactionStateMachine _stateMachine;
    private readonly Lock _lock = new();
    private readonly DbConnection _connection;
    private readonly DbTransaction _transaction;
    private readonly IDatabaseDialect _dialect;
    private int _disposed;
    private volatile bool _isRollbackOnly;
    private string? _rollbackOnlyReason;

    public TransactionContext(
        Guid transactionId,
        DbConnection connection,
        DbTransaction transaction,
        TransactionIsolationLevel isolationLevel,
        TransactionStateMachine stateMachine,
        IDatabaseDialect dialect,
        CancellationToken cancellationToken)
    {
        TransactionId = transactionId;
        _connection = connection ?? throw new ArgumentNullException(nameof(connection));
        _transaction = transaction ?? throw new ArgumentNullException(nameof(transaction));
        IsolationLevel = isolationLevel;
        _stateMachine = stateMachine ?? throw new ArgumentNullException(nameof(stateMachine));
        _dialect = dialect ?? throw new ArgumentNullException(nameof(dialect));
        CancellationToken = cancellationToken;
    }

    /// <inheritdoc/>
    public Guid TransactionId { get; }

    public DbConnection? ActiveConnection => _connection;

    public DbTransaction? ActiveTransaction => _transaction;

    /// <inheritdoc/>
    public DbConnection Connection
    {
        get
        {
            ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) == 1, this);
            return _connection;
        }
    }

    /// <inheritdoc/>
    public DbTransaction Transaction
    {
        get
        {
            ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) == 1, this);
            return _transaction;
        }
    }

    /// <inheritdoc/>
    public TransactionState State => _stateMachine.CurrentState;

    /// <inheritdoc/>
    public TransactionIsolationLevel IsolationLevel { get; }

    /// <inheritdoc/>
    public CancellationToken CancellationToken { get; }

    /// <inheritdoc/>
    public IReadOnlyList<ITransactionEnlistment> Enlistments
    {
        get
        {
            lock (_lock)
            {
                return _enlistments.ToArray();
            }
        }
    }

    /// <inheritdoc/>
    public bool IsRollbackOnly => _isRollbackOnly;

    public string? RollbackOnlyReason => Volatile.Read(ref _rollbackOnlyReason);

    /// <inheritdoc/>
    public void SetRollbackOnly(string reason)
    {
        Interlocked.CompareExchange(ref _rollbackOnlyReason, reason ?? string.Empty, null);
        _isRollbackOnly = true;
    }

    /// <inheritdoc/>
    public Task<ISavepoint> CreateSavepointAsync(string name, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) == 1, this);
        Savepoint.ValidateName(name);
        return PhysicalTransactionHelper.CreateSavepointCoreAsync(_connection, _transaction, _dialect, name, CancellationToken, cancellationToken);
    }

    /// <inheritdoc/>
    public void Enlist(ITransactionEnlistment enlistment)
    {
        ArgumentNullException.ThrowIfNull(enlistment);
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) == 1, this);

        lock (_lock)
        {
            _enlistments.Add(enlistment);
        }
    }

    public Task ExecuteBeforeCommitHooksAsync(CancellationToken cancellationToken) =>
        PhysicalTransactionHelper.ExecuteBeforeCommitHooksAsync(this, Enlistments, cancellationToken);

    public Task ExecuteAfterCommitHooksAsync(CancellationToken cancellationToken) =>
        PhysicalTransactionHelper.ExecuteAfterCommitHooksAsync(this, Enlistments, cancellationToken);

    public Task ExecuteAfterRollbackHooksAsync(CancellationToken cancellationToken) =>
        PhysicalTransactionHelper.ExecuteAfterRollbackHooksAsync(this, Enlistments, cancellationToken);

    public Task ExecuteOnExceptionHooksAsync(Exception exception, CancellationToken cancellationToken) =>
        PhysicalTransactionHelper.ExecuteOnExceptionHooksAsync(this, Enlistments, exception, cancellationToken);

    /// <inheritdoc/>
    public ValueTask DisposeAsync()
    {
        Interlocked.Exchange(ref _disposed, 1);
        return ValueTask.CompletedTask;
    }
}
