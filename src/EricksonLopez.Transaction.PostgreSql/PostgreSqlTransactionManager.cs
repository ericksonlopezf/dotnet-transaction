// Copyright © Erickson Lopez. MIT License.
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;

namespace EricksonLopez.Transaction.PostgreSql;

/// <summary>
/// Coordinates PostgreSQL-specialized transactions via <see cref="ITransactionManager"/>, supporting default lazy/deferred
/// connection and transaction acquisition (<see cref="PostgreSqlTransactionOptions.DeferAcquisitionByDefault"/>)
/// and deterministic <see cref="ITransactionLifecycleInterceptor"/> execution upon physical materialization.
/// </summary>
public sealed class PostgreSqlTransactionManager : ITransactionManager
{
    private readonly TransactionManager _inner;
    private readonly TransactionOptions _defaultTransactionOptions;

    /// <summary>
    /// Initializes a new instance of the <see cref="PostgreSqlTransactionManager"/> class.
    /// </summary>
    /// <param name="connectionFactory">The database connection factory.</param>
    /// <param name="options">Optional default PostgreSQL transaction options.</param>
    /// <param name="logger">Optional diagnostic logger.</param>
    /// <param name="dialects">Optional registered SQL dialects.</param>
    /// <param name="lifecycleInterceptors">Optional lifecycle interceptors invoked when physical transactions open.</param>
    /// <exception cref="ArgumentNullException"><paramref name="connectionFactory"/> is <see langword="null"/>.</exception>
    public PostgreSqlTransactionManager(
        IDbConnectionFactory connectionFactory,
        PostgreSqlTransactionOptions? options = null,
        ILogger<TransactionManager>? logger = null,
        IEnumerable<IDatabaseDialect>? dialects = null,
        IEnumerable<ITransactionLifecycleInterceptor>? lifecycleInterceptors = null)
    {
        _inner = new TransactionManager(connectionFactory, logger, dialects, lifecycleInterceptors);
        PostgreSqlTransactionOptions effective = options ?? new PostgreSqlTransactionOptions();
        _defaultTransactionOptions = new TransactionOptions
        {
            DeferAcquisition = effective.DeferAcquisitionByDefault,
            IsolationLevel = effective.DefaultIsolationLevel,
            Timeout = effective.DefaultTimeout
        };
    }

    /// <inheritdoc />
    public ITransactionContext? CurrentContext => _inner.CurrentContext;

    /// <inheritdoc />
    public Task<ITransaction> BeginAsync(
        TransactionOptions? options = null,
        CancellationToken cancellationToken = default) =>
        _inner.BeginAsync(ResolveOptions(options), cancellationToken);

    /// <inheritdoc />
    public Task ExecuteAsync(
        Func<ITransactionContext, Task> operation,
        TransactionOptions? options = null,
        CancellationToken cancellationToken = default) =>
        _inner.ExecuteAsync(operation, ResolveOptions(options), cancellationToken);

    /// <inheritdoc />
    public Task ExecuteAsync(
        Func<Task> operation,
        TransactionOptions? options = null,
        CancellationToken cancellationToken = default) =>
        _inner.ExecuteAsync(operation, ResolveOptions(options), cancellationToken);

    /// <inheritdoc />
    public Task<TResult> ExecuteAsync<TResult>(
        Func<ITransactionContext, Task<TResult>> operation,
        TransactionOptions? options = null,
        CancellationToken cancellationToken = default) =>
        _inner.ExecuteAsync(operation, ResolveOptions(options), cancellationToken);

    /// <inheritdoc />
    public Task<TResult> ExecuteAsync<TResult>(
        Func<Task<TResult>> operation,
        TransactionOptions? options = null,
        CancellationToken cancellationToken = default) =>
        _inner.ExecuteAsync(operation, ResolveOptions(options), cancellationToken);

    private TransactionOptions ResolveOptions(TransactionOptions? options) =>
        options ?? _defaultTransactionOptions;
}
