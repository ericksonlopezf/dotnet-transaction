// Copyright © Erickson Lopez. MIT License.
using System.Threading;
using System.Threading.Tasks;

namespace EricksonLopez.Transaction;

/// <summary>
/// Defines a lifecycle interceptor invoked immediately after a physical database transaction is opened
/// (for example, to configure transaction-scoped PostgreSQL RLS session variables via <c>set_config(..., true)</c>).
/// </summary>
public interface ITransactionLifecycleInterceptor
{
    /// <summary>
    /// Invoked immediately after a physical database transaction is opened and before user operations execute.
    /// </summary>
    /// <param name="context">The active transaction context containing the connection and transaction.</param>
    /// <param name="cancellationToken">A token to monitor for cancellation requests.</param>
    /// <returns>A task representing the asynchronous initialization operation.</returns>
    Task OnTransactionOpenedAsync(ITransactionContext context, CancellationToken cancellationToken = default);
}
