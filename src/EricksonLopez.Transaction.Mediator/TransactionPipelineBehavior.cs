// Copyright © Erickson Lopez. MIT License.
using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Threading;
using System.Threading.Tasks;
using EricksonLopez.Mediator;
using EricksonLopez.Result;
using EricksonLopez.Transaction.Exceptions;
using Microsoft.Extensions.DependencyInjection;

namespace EricksonLopez.Transaction.Mediator;

/// <summary>
/// Encapsulates mediator command execution within an automatic database transaction boundary,
/// committing on success and rolling back when an unhandled exception is thrown or when a functional
/// failure (<see cref="IResultOutcome.IsFailure"/>) is returned unless configured to commit on failure.
/// </summary>
/// <typeparam name="TRequest">The type of transactional command request being processed.</typeparam>
/// <typeparam name="TResponse">The type of response returned by the command handler.</typeparam>
public sealed class TransactionPipelineBehavior<TRequest, TResponse> : IPipelineBehavior<TRequest, TResponse>
    where TRequest : notnull
{
    private readonly ITransactionManager _transactionManager;
    private readonly IEnumerable<ITransactionEnlistment> _enlistments;
    private readonly TransactionPipelineOptions? _pipelineOptions;

    /// <summary>
    /// Initializes a new instance of the <see cref="TransactionPipelineBehavior{TRequest, TResponse}"/> class.
    /// </summary>
    /// <param name="transactionManager">The transaction coordinator instance.</param>
    /// <param name="enlistments">An optional collection of transaction enlistment lifecycle participants.</param>
    /// <exception cref="ArgumentNullException"><paramref name="transactionManager"/> is <see langword="null"/>.</exception>
    public TransactionPipelineBehavior(
        ITransactionManager transactionManager,
        IEnumerable<ITransactionEnlistment>? enlistments = null)
        : this(transactionManager, enlistments, null)
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="TransactionPipelineBehavior{TRequest, TResponse}"/> class
    /// with optional pipeline configuration.
    /// </summary>
    /// <param name="transactionManager">The transaction coordinator instance.</param>
    /// <param name="enlistments">An optional collection of transaction enlistment lifecycle participants.</param>
    /// <param name="pipelineOptions">Optional global transaction pipeline options.</param>
    /// <exception cref="ArgumentNullException"><paramref name="transactionManager"/> is <see langword="null"/>.</exception>
    [ActivatorUtilitiesConstructor]
    public TransactionPipelineBehavior(
        ITransactionManager transactionManager,
        IEnumerable<ITransactionEnlistment>? enlistments,
        TransactionPipelineOptions? pipelineOptions)
    {
        _transactionManager = transactionManager ?? throw new ArgumentNullException(nameof(transactionManager));
        _enlistments = enlistments ?? [];
        _pipelineOptions = pipelineOptions;
    }

    /// <summary>
    /// Determines whether the specified request participates in an automatic transaction boundary,
    /// either via explicit <see cref="ITransactionalCommand"/> or by CQRS <see cref="ICommand{TResponse}"/> convention,
    /// unless opted out via <see cref="INonTransactionalCommand"/>.
    /// </summary>
    /// <param name="request">The mediator request.</param>
    /// <returns><see langword="true"/> if the request is transactional; otherwise, <see langword="false"/>.</returns>
    [SuppressMessage("Design", "CA1000:Do not declare static members on generic types", Justification = "IsTransactionalRequest operates on the generic TRequest/TResponse parameters of this pipeline behavior.")]
    public static bool IsTransactionalRequest(TRequest request) =>
        request is not INonTransactionalCommand && request is ITransactionalCommand or ICommand<TResponse>;

    /// <summary>
    /// Executes the mediator pipeline step, wrapping transactional requests inside an automatic database transaction boundary.
    /// </summary>
    /// <typeparam name="TNext">The value-type continuation delegate invoking the next pipeline step or handler.</typeparam>
    /// <param name="request">The incoming mediator request instance.</param>
    /// <param name="next">The continuation callback representing the remainder of the pipeline.</param>
    /// <param name="cancellationToken">A token to monitor for cancellation requests during request execution.</param>
    /// <returns>
    /// A <see cref="ValueTask{TResult}"/> representing the asynchronous (or synchronously completed) operation.
    /// The result contains the handler response after transaction commit or rollback completes.
    /// </returns>
    /// <exception cref="ArgumentOutOfRangeException">The resolved <see cref="TransactionOptions.Timeout"/> is less than or equal to <see cref="TimeSpan.Zero"/> and not <see cref="Timeout.InfiniteTimeSpan"/>.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> is canceled before or during execution.</exception>
    /// <exception cref="Exceptions.TransactionTimeoutException">The configured <see cref="TransactionOptions.Timeout"/> expires before the transaction completes.</exception>
    /// <exception cref="AggregateException">An unhandled exception occurs while executing the handler and rolling back the transaction also fails.</exception>
    public async ValueTask<TResponse> Handle<TNext>(
        TRequest request,
        TNext next,
        CancellationToken cancellationToken)
        where TNext : struct, INext<TResponse>
    {
        if (!IsTransactionalRequest(request))
        {
            return await next.InvokeAsync().ConfigureAwait(false);
        }

        TransactionOptions? options = ResolveEffectiveOptions(request);
        ValidateTimeout(options);

        using CancellationTokenSource? timeoutCts = options?.Timeout.HasValue == true
            ? new CancellationTokenSource(options.Timeout.Value)
            : null;
        using CancellationTokenSource? linkedCts = timeoutCts is not null && cancellationToken.CanBeCanceled
            ? CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeoutCts.Token)
            : null;

        CancellationToken combinedToken = linkedCts?.Token ?? timeoutCts?.Token ?? cancellationToken;
        bool isSuppressed = options?.NestedBehavior == NestedTransactionBehavior.Suppress;
        ITransactionContext? priorAmbient = _transactionManager.CurrentContext;

        try
        {
            ITransaction transaction = await _transactionManager
                .BeginAsync(options, combinedToken)
                .ConfigureAwait(false);

            await using (transaction.ConfigureAwait(false))
            {
                ITransactionContext? activeContext = isSuppressed ? null : transaction.Context;

                if (activeContext is not null && !ReferenceEquals(priorAmbient, activeContext))
                {
                    foreach (ITransactionEnlistment enlistment in _enlistments)
                    {
                        activeContext.Enlist(enlistment);
                    }
                }

                TResponse response;
                try
                {
                    response = await next.InvokeAsync().ConfigureAwait(false);
                }
                catch (Exception primaryEx)
                {
                    try
                    {
                        await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
                    }
                    catch (Exception rollbackEx)
                    {
                        throw new AggregateException(
                            "Transaction rollback failed following an unhandled command execution error.",
                            primaryEx,
                            rollbackEx);
                    }

                    throw;
                }

                if (response is IResultOutcome outcome)
                {
                    if (outcome.IsSuccess || ShouldCommitOnFailure(request, response, options, activeContext))
                    {
                        combinedToken.ThrowIfCancellationRequested();
                        await transaction.CommitAsync(combinedToken).ConfigureAwait(false);
                    }
                    else
                    {
                        await transaction.RollbackAsync(combinedToken).ConfigureAwait(false);
                    }
                }
                else
                {
                    combinedToken.ThrowIfCancellationRequested();
                    await transaction.CommitAsync(combinedToken).ConfigureAwait(false);
                }

                return response;
            }
        }
        catch (OperationCanceledException) when (timeoutCts?.IsCancellationRequested == true && !cancellationToken.IsCancellationRequested)
        {
            throw new TransactionTimeoutException(options!.Timeout!.Value);
        }
    }

    private TransactionOptions? ResolveEffectiveOptions(TRequest request)
    {
        TransactionOptions? configured = request is ITransactionalCommandOptions configurable
            ? configurable.TransactionOptions
            : null;

        bool shouldDefer = request is IDeferredTransactionalCommand
            || (configured is null && _pipelineOptions?.DeferAcquisitionByDefault == true);

        if (!shouldDefer)
        {
            return configured;
        }

        if (configured is null)
        {
            return TransactionOptions.Deferred;
        }

        return configured.DeferAcquisition
            ? configured
            : configured with { DeferAcquisition = true };
    }

    private static bool ShouldCommitOnFailure(
        TRequest request,
        TResponse response,
        TransactionOptions? options,
        ITransactionContext? context)
    {
        if (context?.IsRollbackOnly == true)
        {
            return false;
        }

        if (request is ICommitOnFailureCommand || options?.CommitOnFailure == true)
        {
            return true;
        }

        if (request is IConditionalCommitCommand<TResponse> conditional)
        {
            return conditional.ShouldCommit(response);
        }

        return false;
    }

    private static void ValidateTimeout(TransactionOptions? options)
    {
        if (options?.Timeout.HasValue == true &&
            options.Timeout.Value <= TimeSpan.Zero &&
            options.Timeout.Value != Timeout.InfiniteTimeSpan)
        {
            throw new ArgumentOutOfRangeException(
                nameof(options),
                options.Timeout.Value,
                "TransactionOptions.Timeout must be greater than TimeSpan.Zero.");
        }
    }
}
