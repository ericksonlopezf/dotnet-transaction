// Copyright © Erickson Lopez. MIT License.
using System;
using System.Threading;
using System.Threading.Tasks;

namespace EricksonLopez.Transaction.Dapper.Internal;

/// <summary>
/// Disposes a linked <see cref="CancellationTokenSource"/> deterministically when the enclosing transaction
/// commits, rolls back, or encounters an unhandled exception.
/// </summary>
internal sealed class DisposableTokenEnlistment : ITransactionEnlistment
{
    private CancellationTokenSource? _cts;

    public DisposableTokenEnlistment(CancellationTokenSource cts)
    {
        _cts = cts;
    }

    public Task AfterCommitAsync(ITransactionContext context, CancellationToken cancellationToken = default)
    {
        Release();
        return Task.CompletedTask;
    }

    public Task AfterRollbackAsync(ITransactionContext context, CancellationToken cancellationToken = default)
    {
        Release();
        return Task.CompletedTask;
    }

    public Task OnExceptionAsync(ITransactionContext context, Exception exception, CancellationToken cancellationToken = default)
    {
        Release();
        return Task.CompletedTask;
    }

    private void Release() => Interlocked.Exchange(ref _cts, null)?.Dispose();
}
