// Copyright © Erickson Lopez. MIT License.

namespace EricksonLopez.Transaction.Mediator;

/// <summary>
/// Defines a marker interface instructing <see cref="TransactionPipelineBehavior{TRequest, TResponse}"/> to enable
/// <see cref="TransactionOptions.DeferAcquisition"/> so a physical database connection and <c>BEGIN TRANSACTION</c>
/// are acquired lazily only when the first SQL operation executes.
/// </summary>
public interface IDeferredTransactionalCommand
{
}
