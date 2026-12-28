// Copyright © Erickson Lopez. MIT License.
using System;
using System.Threading;
using System.Threading.Tasks;

namespace EricksonLopez.Transaction.Internal;

/// <summary>
/// Represents an <see cref="ITransaction"/> whose underlying <see cref="System.Data.Common.DbConnection"/> and
/// <see cref="System.Data.Common.DbTransaction"/> are acquired lazily on first SQL execution via <see cref="DeferredTransactionContext"/>,
/// delegating full lifecycle state-machine, hook, and telemetry coordination to <see cref="PhysicalTransaction"/>.
/// </summary>
internal sealed class DeferredPhysicalTransaction : ITransaction
{
    private readonly PhysicalTransaction _inner;

    public DeferredPhysicalTransaction(
        DeferredTransactionContext context,
        TransactionStateMachine stateMachine,
        TransactionOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        _inner = new PhysicalTransaction(
            context,
            stateMachine,
            options.OwnsConnection,
            options.TransactionName,
            options.SanitizeTelemetryMetadata);
    }

    /// <inheritdoc />
    public Guid TransactionId => _inner.TransactionId;

    /// <inheritdoc />
    public ITransactionContext Context => _inner.Context;

    /// <inheritdoc />
    public TransactionState State => _inner.State;

    /// <inheritdoc />
    public Task CommitAsync(CancellationToken cancellationToken = default) =>
        _inner.CommitAsync(cancellationToken);

    /// <inheritdoc />
    public Task RollbackAsync(CancellationToken cancellationToken = default) =>
        _inner.RollbackAsync(cancellationToken);

    /// <inheritdoc />
    public Task<ISavepoint> CreateSavepointAsync(string name, CancellationToken cancellationToken = default) =>
        _inner.CreateSavepointAsync(name, cancellationToken);

    /// <inheritdoc />
    public ValueTask DisposeAsync() => _inner.DisposeAsync();
}
