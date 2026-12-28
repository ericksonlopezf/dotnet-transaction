// Copyright © Erickson Lopez. MIT License.
using System;
using System.Collections.Generic;
using System.Data;
using System.Data.Common;
using System.Threading;
using System.Threading.Tasks;
using EricksonLopez.Transaction.Diagnostics;
using EricksonLopez.Transaction.Dialects;

namespace EricksonLopez.Transaction.Internal;

/// <summary>
/// Shared internal ADO.NET connection acquisition, savepoint fallback, and enlistment hook execution routines
/// used by both eager and deferred transaction lifecycles.
/// </summary>
internal static class PhysicalTransactionHelper
{
    public static async Task<(DbConnection Connection, DbTransaction Transaction, IDatabaseDialect Dialect)> AcquireAndBeginAsync(
        IDbConnectionFactory connectionFactory,
        TransactionOptions options,
        IEnumerable<IDatabaseDialect>? dialects,
        CancellationToken cancellationToken)
    {
        DbConnection? connection = await connectionFactory.CreateConnectionAsync(cancellationToken).ConfigureAwait(false);
        if (connection is null)
        {
            throw new InvalidOperationException("The configured IDbConnectionFactory returned a null DbConnection instance.");
        }

        DbTransaction? dbTx = null;
        try
        {
            if (connection.State == ConnectionState.Broken)
            {
                await connection.CloseAsync().ConfigureAwait(false);
            }

            if (connection.State != ConnectionState.Open)
            {
                await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
            }

            IDatabaseDialect dialect = DialectResolver.Resolve(connection, dialects);
            if (options.ReadOnly && dialect is IPreBeginTransactionDialect preBeginDialect)
            {
                await preBeginDialect.ApplyPreBeginReadOnlyModeAsync(connection, cancellationToken).ConfigureAwait(false);
            }

            IsolationLevel systemIsolation = IsolationLevelConverter.ToSystemIsolationLevel(options.IsolationLevel);
            dbTx = await connection.BeginTransactionAsync(systemIsolation, cancellationToken).ConfigureAwait(false);

            if (options.ReadOnly)
            {
                await dialect.ApplyReadOnlyModeAsync(connection, dbTx, cancellationToken).ConfigureAwait(false);
            }

            return (connection, dbTx, dialect);
        }
        catch
        {
            await CleanupFailedInitializationAsync(connection, dbTx, options.OwnsConnection).ConfigureAwait(false);
            throw;
        }
    }

    public static async Task CleanupFailedInitializationAsync(
        DbConnection? connection,
        DbTransaction? dbTx,
        bool ownsConnection)
    {
        if (dbTx is not null)
        {
            try
            {
                await dbTx.DisposeAsync().ConfigureAwait(false);
            }
            catch
            {
                // Ensure owned connection disposal still runs if transaction disposal fails
            }
        }

        if (connection is not null && ownsConnection)
        {
            await connection.DisposeAsync().ConfigureAwait(false);
        }
    }

    [System.Diagnostics.CodeAnalysis.SuppressMessage("csharpsquid", "S2077:Use a parameterized query instead of string formatting", Justification = "Savepoint identifiers cannot be parameterized in SQL syntax and the identifier is validated to contain only alphanumeric characters and underscores.")]
    public static async Task<ISavepoint> CreateSavepointCoreAsync(
        DbConnection connection,
        DbTransaction transaction,
        IDatabaseDialect dialect,
        string name,
        CancellationToken contextToken,
        CancellationToken cancellationToken)
    {
        Savepoint.ValidateName(name);
        (CancellationToken combinedToken, CancellationTokenSource? linkedCts) = CancellationTokenMerger.Merge(contextToken, cancellationToken);
        using (linkedCts)
        {
            try
            {
                await transaction.SaveAsync(name, combinedToken).ConfigureAwait(false);
            }
            catch (NotSupportedException)
            {
                string saveSql = dialect.GetSavepointCreationSql(name);
                try
                {
                    DbCommand cmd = connection.CreateCommand();
                    await using (cmd.ConfigureAwait(false))
                    {
                        cmd.Transaction = transaction;
                        cmd.CommandText = saveSql;
                        await cmd.ExecuteNonQueryAsync(combinedToken).ConfigureAwait(false);
                    }
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    throw new NotSupportedException($"The underlying database provider '{connection.GetType().Name}' does not support savepoints.", ex);
                }
            }

            TransactionDiagnostics.RecordSavepointCreated();
            return new Savepoint(transaction, name, dialect);
        }
    }

    public static async Task ExecuteBeforeCommitHooksAsync(
        ITransactionContext context,
        IReadOnlyList<ITransactionEnlistment> hooks,
        CancellationToken cancellationToken)
    {
        foreach (ITransactionEnlistment hook in hooks)
        {
            await hook.BeforeCommitAsync(context, cancellationToken).ConfigureAwait(false);
        }
    }

    public static async Task ExecuteAfterCommitHooksAsync(
        ITransactionContext context,
        IReadOnlyList<ITransactionEnlistment> hooks,
        CancellationToken cancellationToken)
    {
        foreach (ITransactionEnlistment hook in hooks)
        {
            await hook.AfterCommitAsync(context, cancellationToken).ConfigureAwait(false);
        }
    }

    public static async Task ExecuteAfterRollbackHooksAsync(
        ITransactionContext context,
        IReadOnlyList<ITransactionEnlistment> hooks,
        CancellationToken cancellationToken)
    {
        foreach (ITransactionEnlistment hook in hooks)
        {
            try
            {
                await hook.AfterRollbackAsync(context, cancellationToken).ConfigureAwait(false);
            }
            catch
            {
                // Suppress secondary failures during rollback hook executions
            }
        }
    }

    public static async Task ExecuteOnExceptionHooksAsync(
        ITransactionContext context,
        IReadOnlyList<ITransactionEnlistment> hooks,
        Exception exception,
        CancellationToken cancellationToken)
    {
        foreach (ITransactionEnlistment hook in hooks)
        {
            try
            {
                await hook.OnExceptionAsync(context, exception, cancellationToken).ConfigureAwait(false);
            }
            catch
            {
                // Suppress secondary failures during exception hook executions
            }
        }
    }
}
