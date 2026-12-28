// Copyright © Erickson Lopez. MIT License.
using System.Data;
using System.Data.Common;
using System.Threading;
using System.Threading.Tasks;

namespace EricksonLopez.Transaction.Tests;

internal sealed class ReentrantLifecycleInterceptor : ITransactionLifecycleInterceptor
{
    public int OpenedCount { get; private set; }

    public ConnectionState LastObservedConnectionState { get; private set; }

    public bool HadNonNullTransaction { get; private set; }

    public Task OnTransactionOpenedAsync(ITransactionContext context, CancellationToken cancellationToken = default)
    {
        OpenedCount++;
        DbConnection conn = context.Connection;
        DbTransaction tx = context.Transaction;
        LastObservedConnectionState = conn.State;
        HadNonNullTransaction = tx is not null;
        return Task.CompletedTask;
    }
}
