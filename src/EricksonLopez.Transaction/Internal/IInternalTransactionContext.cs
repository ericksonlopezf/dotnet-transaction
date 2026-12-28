// Copyright © Erickson Lopez. MIT License.
using System;
using System.Data.Common;
using System.Threading;
using System.Threading.Tasks;

namespace EricksonLopez.Transaction.Internal;

/// <summary>
/// Internal contract unifying eager <see cref="TransactionContext"/> and lazy <see cref="DeferredTransactionContext"/>
/// lifecycle and hook execution semantics for <see cref="PhysicalTransaction"/>.
/// </summary>
internal interface IInternalTransactionContext : ITransactionContext
{
    string? RollbackOnlyReason { get; }

    DbConnection? ActiveConnection { get; }

    DbTransaction? ActiveTransaction { get; }

    Task ExecuteBeforeCommitHooksAsync(CancellationToken cancellationToken);

    Task ExecuteAfterCommitHooksAsync(CancellationToken cancellationToken);

    Task ExecuteAfterRollbackHooksAsync(CancellationToken cancellationToken);

    Task ExecuteOnExceptionHooksAsync(Exception exception, CancellationToken cancellationToken);
}
