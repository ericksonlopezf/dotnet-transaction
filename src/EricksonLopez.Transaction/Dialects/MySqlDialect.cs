// Copyright © Erickson Lopez. MIT License.
using System;
using System.Data.Common;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;

namespace EricksonLopez.Transaction.Dialects;

internal sealed class MySqlDialect : IDatabaseDialect, IPreBeginTransactionDialect
{
    private static readonly object PreAppliedMarker = new();
    private readonly ConditionalWeakTable<DbConnection, object> _preConfiguredConnections = new();

    public bool CanHandle(DbConnection connection)
    {
        string? fullName = connection.GetType().FullName;
        return fullName?.StartsWith("MySqlConnector.", StringComparison.Ordinal) == true ||
               fullName?.StartsWith("MySql.Data.MySqlClient.", StringComparison.Ordinal) == true;
    }

    public async Task ApplyPreBeginReadOnlyModeAsync(DbConnection connection, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(connection);
        DbCommand cmd = connection.CreateCommand();
        await using (cmd.ConfigureAwait(false))
        {
            cmd.CommandText = "SET TRANSACTION READ ONLY;";
            await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        _preConfiguredConnections.AddOrUpdate(connection, PreAppliedMarker);
    }

    public async Task ApplyReadOnlyModeAsync(DbConnection connection, DbTransaction transaction, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(connection);
        if (_preConfiguredConnections.Remove(connection))
        {
            return;
        }

        DbCommand cmd = connection.CreateCommand();
        await using (cmd.ConfigureAwait(false))
        {
            cmd.Transaction = transaction;
            cmd.CommandText = "SET TRANSACTION READ ONLY;";
            await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    public string GetSavepointCreationSql(string savepointName) => $"SAVEPOINT {savepointName};";
    public string GetSavepointRollbackSql(string savepointName) => $"ROLLBACK TO SAVEPOINT {savepointName};";
    public string? GetSavepointReleaseSql(string savepointName) => $"RELEASE SAVEPOINT {savepointName};";
}
