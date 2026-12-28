// Copyright © Erickson Lopez. MIT License.
using System.Data.Common;
using System.Threading;
using System.Threading.Tasks;

namespace EricksonLopez.Transaction.Dialects;

/// <summary>
/// Internal capability interface for SQL dialects (such as MySQL and MariaDB) that require
/// <c>SET TRANSACTION READ ONLY</c> to execute prior to <c>START TRANSACTION</c> / <see cref="DbConnection.BeginTransactionAsync(System.Data.IsolationLevel, CancellationToken)"/>.
/// </summary>
internal interface IPreBeginTransactionDialect
{
    Task ApplyPreBeginReadOnlyModeAsync(DbConnection connection, CancellationToken cancellationToken = default);
}
