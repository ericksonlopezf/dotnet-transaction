// Copyright © Erickson Lopez. MIT License.
using System;
using System.Data.Common;
using System.Threading;
using System.Threading.Tasks;
using Npgsql;

namespace EricksonLopez.Transaction.PostgreSql;

/// <summary>
/// Provides an <see cref="IDbConnectionFactory"/> implementation for PostgreSQL databases using <see cref="NpgsqlDataSource"/>.
/// </summary>
public sealed class PostgreSqlConnectionFactory : IDbConnectionFactory, IAsyncDisposable, IDisposable
{
    private readonly NpgsqlDataSource _dataSource;
    private readonly bool _ownsDataSource;

    /// <summary>
    /// Initializes a new instance of the <see cref="PostgreSqlConnectionFactory"/> class with an <see cref="NpgsqlDataSource"/>.
    /// </summary>
    /// <param name="dataSource">The configured PostgreSQL data source.</param>
    /// <exception cref="ArgumentNullException"><paramref name="dataSource"/> is <see langword="null"/>.</exception>
    public PostgreSqlConnectionFactory(NpgsqlDataSource dataSource)
    {
        _dataSource = dataSource ?? throw new ArgumentNullException(nameof(dataSource));
        _ownsDataSource = false;
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="PostgreSqlConnectionFactory"/> class with a connection string.
    /// </summary>
    /// <param name="connectionString">The PostgreSQL database connection string.</param>
    /// <exception cref="ArgumentNullException"><paramref name="connectionString"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="connectionString"/> is empty or consists only of white-space characters.</exception>
    public PostgreSqlConnectionFactory(string connectionString)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);
        _dataSource = NpgsqlDataSource.Create(connectionString);
        _ownsDataSource = true;
    }

    /// <inheritdoc/>
    public async ValueTask<DbConnection> CreateConnectionAsync(CancellationToken cancellationToken = default)
    {
        return await _dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc/>
    public DbConnection CreateConnection()
    {
        return _dataSource.CreateConnection();
    }

    /// <summary>
    /// Asynchronously disposes the internally created <see cref="NpgsqlDataSource"/> when this factory owns it.
    /// </summary>
    /// <remarks>
    /// When constructed from a caller-supplied <see cref="NpgsqlDataSource"/>, ownership remains with the caller
    /// and this method completes immediately without disposing the external data source.
    /// </remarks>
    /// <returns>A <see cref="ValueTask"/> representing the asynchronous (or synchronously completed) disposal operation.</returns>
    public async ValueTask DisposeAsync()
    {
        if (_ownsDataSource)
        {
            await _dataSource.DisposeAsync().ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Synchronously disposes the internally created <see cref="NpgsqlDataSource"/> when this factory owns it.
    /// </summary>
    /// <remarks>
    /// When constructed from a caller-supplied <see cref="NpgsqlDataSource"/>, ownership remains with the caller
    /// and this method does not dispose the external data source.
    /// </remarks>
    public void Dispose()
    {
        if (_ownsDataSource)
        {
            _dataSource.Dispose();
        }
    }
}
