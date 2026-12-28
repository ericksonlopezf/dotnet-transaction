// Copyright © Erickson Lopez. MIT License.
using System;
using System.Collections.Generic;
using System.Data.Common;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using EricksonLopez.Transaction.Exceptions;
using EricksonLopez.Transaction.Internal;
using Microsoft.Extensions.Logging;

namespace EricksonLopez.Transaction;

/// <summary>
/// Provides transaction coordination, ambient context propagation, and savepoint management.
/// </summary>
public sealed partial class TransactionManager : ITransactionManager
{
    private sealed class AmbientScopeNode
    {
        public AmbientScopeNode? Parent { get; }
        public ITransactionContext? Context { get; set; }
        public bool IsDisposed { get; set; } = true;

        public AmbientScopeNode(AmbientScopeNode? parent)
        {
            Parent = parent;
        }
    }

    private readonly AsyncLocal<AmbientScopeNode?> _ambientScopeHolder = new();
    internal static readonly AsyncLocal<bool> IsSuppressedHolder = new();
    internal static readonly AsyncLocal<bool> IsManagedSuppressedHolder = new();
    private readonly IDbConnectionFactory _connectionFactory;
    private readonly ILogger<TransactionManager>? _logger;
    private readonly IEnumerable<IDatabaseDialect>? _dialects;
    private readonly IEnumerable<ITransactionLifecycleInterceptor>? _lifecycleInterceptors;

    /// <summary>
    /// Initializes a new instance of the <see cref="TransactionManager"/> class with the specified connection factory.
    /// </summary>
    /// <param name="connectionFactory">The database connection factory used to create database connections.</param>
    /// <param name="logger">An optional logger instance for diagnostic reporting.</param>
    /// <param name="dialects">An optional collection of database dialects to use for provider-specific SQL generation.</param>
    /// <param name="lifecycleInterceptors">An optional collection of lifecycle interceptors invoked when physical transactions open.</param>
    /// <exception cref="ArgumentNullException"><paramref name="connectionFactory"/> is <see langword="null"/>.</exception>
    public TransactionManager(
        IDbConnectionFactory connectionFactory,
        ILogger<TransactionManager>? logger = null,
        IEnumerable<IDatabaseDialect>? dialects = null,
        IEnumerable<ITransactionLifecycleInterceptor>? lifecycleInterceptors = null)
    {
        _connectionFactory = connectionFactory ?? throw new ArgumentNullException(nameof(connectionFactory));
        _logger = logger;
        _dialects = dialects;
        _lifecycleInterceptors = lifecycleInterceptors;
    }

    /// <inheritdoc/>
    public ITransactionContext? CurrentContext
    {
        get
        {
            if (IsSuppressedHolder.Value && !IsManagedSuppressedHolder.Value)
            {
                return null;
            }

            AmbientScopeNode? node = _ambientScopeHolder.Value;
            while (node is not null && (node.IsDisposed || node.Context?.State == TransactionState.Disposed))
            {
                node = node.Parent;
            }

            return node?.Context;
        }
    }

    /// <inheritdoc/>
    public Task<ITransaction> BeginAsync(
        TransactionOptions? options = null,
        CancellationToken cancellationToken = default) =>
        BeginAsyncCore(options ?? TransactionOptions.Default, attachScopeTimeout: true, cancellationToken);

    private Task<ITransaction> BeginAsyncCore(
        TransactionOptions effectiveOptions,
        bool attachScopeTimeout,
        CancellationToken cancellationToken)
    {
        ValidateOptions(effectiveOptions);

        if (effectiveOptions.NestedBehavior == NestedTransactionBehavior.Suppress)
        {
            if (_logger is not null)
            {
                Log.SuppressedScopeBeginning(_logger);
            }

            var suppressedNode = new AmbientScopeNode(_ambientScopeHolder.Value)
            {
                IsDisposed = false
            };
            _ambientScopeHolder.Value = suppressedNode;

            return Task.FromResult<ITransaction>(new SuppressedTransactionScope(() => ReleaseScopeNode(suppressedNode)));
        }

        ITransactionContext? current = CurrentContext;
        CancellationToken effectiveToken = cancellationToken;
        CancellationTokenSource? scopeTimeoutCts = null;
        CancellationTokenSource? scopeLinkedCts = null;

        if (attachScopeTimeout && effectiveOptions.Timeout.HasValue)
        {
            scopeTimeoutCts = new CancellationTokenSource(effectiveOptions.Timeout.Value);
            if (cancellationToken.CanBeCanceled)
            {
                scopeLinkedCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, scopeTimeoutCts.Token);
                effectiveToken = scopeLinkedCts.Token;
            }
            else
            {
                effectiveToken = scopeTimeoutCts.Token;
            }
        }

        Action? cleanupTimeout = scopeTimeoutCts is not null
            ? () =>
            {
                scopeLinkedCts?.Dispose();
                scopeTimeoutCts.Dispose();
            }
        : null;

        if (current is not null)
        {
            switch (effectiveOptions.NestedBehavior)
            {
                case NestedTransactionBehavior.UseSavepoint:
                    return BeginSavepointScopeAsync(current, effectiveOptions, cleanupTimeout, effectiveToken);
                case NestedTransactionBehavior.JoinExisting:
                    cleanupTimeout?.Invoke();
                    return Task.FromResult<ITransaction>(new JoinExistingTransactionScope(current));
                case NestedTransactionBehavior.RequireNew:
                    return BeginPhysicalTransactionScopeAsync(effectiveOptions, cleanupTimeout, effectiveToken);
                default:
                    return BeginSavepointScopeAsync(current, effectiveOptions, cleanupTimeout, effectiveToken);
            }
        }

        return BeginPhysicalTransactionScopeAsync(effectiveOptions, cleanupTimeout, effectiveToken);
    }

    /// <inheritdoc/>
    public Task ExecuteAsync(
        Func<ITransactionContext, Task> operation,
        TransactionOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(operation);
        return ExecuteCoreAsync(
            async tx =>
            {
                await operation(tx.Context).ConfigureAwait(false);
                return default(ValueTuple);
            },
            options,
            rejectSuppress: true,
            suppressHint: "ExecuteAsync(Func<Task>)",
            cancellationToken);
    }

    /// <inheritdoc/>
    public Task ExecuteAsync(
        Func<Task> operation,
        TransactionOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(operation);
        return ExecuteCoreAsync(
            async _ =>
            {
                await operation().ConfigureAwait(false);
                return default(ValueTuple);
            },
            options,
            rejectSuppress: false,
            suppressHint: null,
            cancellationToken);
    }

    /// <inheritdoc/>
    public Task<TResult> ExecuteAsync<TResult>(
        Func<ITransactionContext, Task<TResult>> operation,
        TransactionOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(operation);
        return ExecuteCoreAsync(
            tx => operation(tx.Context),
            options,
            rejectSuppress: true,
            suppressHint: "ExecuteAsync(Func<Task<TResult>>)",
            cancellationToken);
    }

    /// <inheritdoc/>
    public Task<TResult> ExecuteAsync<TResult>(
        Func<Task<TResult>> operation,
        TransactionOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(operation);
        return ExecuteCoreAsync(
            _ => operation(),
            options,
            rejectSuppress: false,
            suppressHint: null,
            cancellationToken);
    }

    private async Task<TResult> ExecuteCoreAsync<TResult>(
        Func<ITransaction, Task<TResult>> invokeOperation,
        TransactionOptions? options,
        bool rejectSuppress,
        string? suppressHint,
        CancellationToken cancellationToken)
    {
        TransactionOptions effectiveOptions = options ?? TransactionOptions.Default;
        ValidateOptions(effectiveOptions);

        if (rejectSuppress && effectiveOptions.NestedBehavior == NestedTransactionBehavior.Suppress)
        {
            throw new InvalidOperationException(
                $"Cannot pass an ITransactionContext operation to a suppressed transaction scope. Use {suppressHint} instead.");
        }

        using CancellationTokenSource? timeoutCts = effectiveOptions.Timeout.HasValue
            ? new CancellationTokenSource(effectiveOptions.Timeout.Value)
            : null;
        using CancellationTokenSource? linkedCts = timeoutCts is not null && cancellationToken.CanBeCanceled
            ? CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeoutCts.Token)
            : null;

        CancellationToken combinedToken = linkedCts?.Token ?? timeoutCts?.Token ?? cancellationToken;

        try
        {
            ITransaction transaction = await BeginAsyncCore(effectiveOptions, attachScopeTimeout: false, combinedToken).ConfigureAwait(false);
            await using (transaction.ConfigureAwait(false))
            {
                TResult result = await invokeOperation(transaction).ConfigureAwait(false);
                combinedToken.ThrowIfCancellationRequested();
                await transaction.CommitAsync(combinedToken).ConfigureAwait(false);
                return result;
            }
        }
        catch (OperationCanceledException) when (timeoutCts?.IsCancellationRequested == true && !cancellationToken.IsCancellationRequested)
        {
            if (_logger is not null)
            {
                Log.TransactionTimeoutExceeded(_logger, effectiveOptions.Timeout!.Value);
            }

            throw new TransactionTimeoutException(effectiveOptions.Timeout!.Value);
        }
    }

    private Task<ITransaction> BeginPhysicalTransactionScopeAsync(
        TransactionOptions options,
        Action? cleanupTimeout,
        CancellationToken cancellationToken)
    {
        var scopeNode = new AmbientScopeNode(_ambientScopeHolder.Value);
        _ambientScopeHolder.Value = scopeNode;

        if (options.DeferAcquisition)
        {
            var stateMachine = new TransactionStateMachine(TransactionState.Active);
            var deferredContext = new DeferredTransactionContext(
                Guid.NewGuid(),
                options,
                stateMachine,
                _connectionFactory,
                _dialects,
                _lifecycleInterceptors,
                cancellationToken);
            var deferredTx = new DeferredPhysicalTransaction(deferredContext, stateMachine, options);

            scopeNode.Context = deferredContext;
            scopeNode.IsDisposed = false;

            return Task.FromResult<ITransaction>(new AmbientTransactionScope(
                deferredTx,
                () =>
                {
                    ReleaseScopeNode(scopeNode);
                    cleanupTimeout?.Invoke();
                }));
        }

        return CreatePhysicalTransactionScopeAsync(scopeNode, options, cleanupTimeout, cancellationToken);
    }

    private async Task<ITransaction> CreatePhysicalTransactionScopeAsync(
        AmbientScopeNode scopeNode,
        TransactionOptions options,
        Action? cleanupTimeout,
        CancellationToken cancellationToken)
    {
        DbConnection? connection = null;
        DbTransaction? dbTx = null;

        try
        {
            (connection, dbTx, IDatabaseDialect dialect) =
                await PhysicalTransactionHelper.AcquireAndBeginAsync(_connectionFactory, options, _dialects, cancellationToken).ConfigureAwait(false);

            var stateMachine = new TransactionStateMachine(TransactionState.Active);
            var context = new TransactionContext(
                Guid.NewGuid(),
                connection,
                dbTx,
                isolationLevel: options.IsolationLevel,
                stateMachine,
                dialect,
                cancellationToken);

            if (_lifecycleInterceptors is not null)
            {
                foreach (ITransactionLifecycleInterceptor interceptor in _lifecycleInterceptors)
                {
                    await interceptor.OnTransactionOpenedAsync(context, cancellationToken).ConfigureAwait(false);
                }
            }

            var physicalTx = new PhysicalTransaction(
                context,
                stateMachine,
                connection,
                dbTx,
                ownsConnection: options.OwnsConnection,
                transactionName: options.TransactionName,
                sanitizeTelemetryMetadata: options.SanitizeTelemetryMetadata);

            scopeNode.Context = context;
            scopeNode.IsDisposed = false;

            return new AmbientTransactionScope(
                physicalTx,
                () =>
                {
                    ReleaseScopeNode(scopeNode);
                    cleanupTimeout?.Invoke();
                });
        }
        catch
        {
            ReleaseScopeNode(scopeNode);
            cleanupTimeout?.Invoke();
            await PhysicalTransactionHelper.CleanupFailedInitializationAsync(connection, dbTx, options.OwnsConnection).ConfigureAwait(false);
            throw;
        }
    }

    private Task<ITransaction> BeginSavepointScopeAsync(
        ITransactionContext currentContext,
        TransactionOptions options,
        Action? cleanupTimeout,
        CancellationToken cancellationToken)
    {
        var scopeNode = new AmbientScopeNode(_ambientScopeHolder.Value);
        _ambientScopeHolder.Value = scopeNode;

        return CreateSavepointScopeAsync(scopeNode, currentContext, options, cleanupTimeout, cancellationToken);
    }

    private async Task<ITransaction> CreateSavepointScopeAsync(
        AmbientScopeNode scopeNode,
        ITransactionContext currentContext,
        TransactionOptions options,
        Action? cleanupTimeout,
        CancellationToken cancellationToken)
    {
        try
        {
            string savepointName = ResolveSafeSavepointName(options.TransactionName);
            ISavepoint savepoint = await currentContext.CreateSavepointAsync(savepointName, cancellationToken).ConfigureAwait(false);
            var savepointScope = new SavepointTransactionScope(currentContext, savepoint);
            scopeNode.Context = savepointScope.Context;
            scopeNode.IsDisposed = false;
            return new AmbientTransactionScope(
                savepointScope,
                () =>
                {
                    ReleaseScopeNode(scopeNode);
                    cleanupTimeout?.Invoke();
                });
        }
        catch
        {
            ReleaseScopeNode(scopeNode);
            cleanupTimeout?.Invoke();
            throw;
        }
    }

    private void ReleaseScopeNode(AmbientScopeNode scopeNode)
    {
        scopeNode.IsDisposed = true;
        scopeNode.Context = null;

        AmbientScopeNode? head = _ambientScopeHolder.Value;
        while (head is not null && head.IsDisposed)
        {
            head = head.Parent;
        }

        _ambientScopeHolder.Value = head;
    }

    private static string ResolveSafeSavepointName(string? transactionName)
    {
        if (string.IsNullOrWhiteSpace(transactionName))
        {
            return $"sp_{Guid.NewGuid():N}"[..24];
        }

        if (IsDirectSavepointIdentifier(transactionName))
        {
            return transactionName;
        }

        int maxPrefix = Math.Min(transactionName.Length, 15);
        var sb = new StringBuilder("sp_", capacity: 28);
        for (int i = 0; i < maxPrefix; i++)
        {
            char c = transactionName[i];
            sb.Append(char.IsAsciiLetterOrDigit(c) || c == '_' ? c : '_');
        }

        sb.Append('_');
        sb.Append(Guid.NewGuid().ToString("N").AsSpan(0, 8));
        return sb.ToString();
    }

    private static bool IsDirectSavepointIdentifier(string candidate)
    {
        if (candidate.Length > 63)
        {
            return false;
        }

        char first = candidate[0];
        if (!char.IsAsciiLetter(first) && first != '_')
        {
            return false;
        }

        foreach (char c in candidate)
        {
            if (!char.IsAsciiLetterOrDigit(c) && c != '_')
            {
                return false;
            }
        }

        return true;
    }

    private static void ValidateOptions(TransactionOptions options)
    {
        if (options.Timeout.HasValue &&
            options.Timeout.Value <= TimeSpan.Zero &&
            options.Timeout.Value != Timeout.InfiniteTimeSpan)
        {
            throw new ArgumentOutOfRangeException(
                nameof(options),
                options.Timeout.Value,
                "TransactionOptions.Timeout must be greater than TimeSpan.Zero.");
        }
    }

    private static partial class Log
    {
        [LoggerMessage(EventId = 1, Level = LogLevel.Debug, Message = "Beginning suppressed transaction scope. Ambient context will be suspended.")]
        public static partial void SuppressedScopeBeginning(ILogger logger);

        [LoggerMessage(EventId = 2, Level = LogLevel.Warning, Message = "Transaction execution exceeded its configured timeout of {Timeout}.")]
        public static partial void TransactionTimeoutExceeded(ILogger logger, TimeSpan timeout);
    }
}
