// Copyright © Erickson Lopez. MIT License.
using System;
using System.Data;
using System.Data.Common;
using System.Threading;
using System.Threading.Tasks;
using EricksonLopez.Transaction;
using Microsoft.EntityFrameworkCore;

namespace EricksonLopez.Transaction.EntityFrameworkCore;

/// <summary>
/// Provides extension methods for integrating Entity Framework Core with the EricksonLopez.Transaction ecosystem.
/// </summary>
public static class DbContextTransactionExtensions
{
    /// <summary>
    /// Enlists the specified <see cref="DbContext"/> into the active transaction managed by <paramref name="transactionContext"/>.
    /// </summary>
    /// <param name="dbContext">The Entity Framework Core database context.</param>
    /// <param name="transactionContext">The active transaction context.</param>
    /// <param name="cancellationToken">A token that can be used to cancel the asynchronous operation.</param>
    /// <returns>A task representing the asynchronous operation.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="dbContext"/> or <paramref name="transactionContext"/> is <see langword="null"/>.</exception>
    /// <exception cref="InvalidOperationException"><paramref name="dbContext"/> is already bound to a different open <see cref="DbConnection"/> instance.</exception>
    public static Task UseTransactionAsync(
        this DbContext dbContext,
        ITransactionContext transactionContext,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(dbContext);
        ArgumentNullException.ThrowIfNull(transactionContext);

        return UseTransactionCoreAsync(dbContext, transactionContext, cancellationToken);
    }

    private static async Task UseTransactionCoreAsync(
        DbContext dbContext,
        ITransactionContext transactionContext,
        CancellationToken cancellationToken)
    {
        if (transactionContext is IDeferredTransactionContext { IsMaterialized: false } deferred)
        {
            await deferred.EnsureMaterializedAsync(cancellationToken).ConfigureAwait(false);
        }

        DbConnection activeConnection = transactionContext.Connection;
        DbConnection? contextConnection = dbContext.Database.GetDbConnection();

        if (!ReferenceEquals(contextConnection, activeConnection))
        {
            if (contextConnection is null || contextConnection.State == ConnectionState.Closed)
            {
                dbContext.Database.SetDbConnection(activeConnection, contextOwnsConnection: false);
            }
            else
            {
                throw new InvalidOperationException(
                    "The DbContext is already bound to a different open DbConnection instance than the active ITransactionContext. " +
                    "Configure the DbContext to share the ambient connection or leave its connection closed before calling UseTransactionAsync.");
            }
        }

        await dbContext.Database.UseTransactionAsync(transactionContext.Transaction, cancellationToken).ConfigureAwait(false);
    }
}
