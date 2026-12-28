// Copyright © Erickson Lopez. MIT License.

namespace EricksonLopez.Transaction.Mediator;

/// <summary>
/// Defines a marker interface instructing <see cref="TransactionPipelineBehavior{TRequest, TResponse}"/> to bypass
/// automatic transaction creation so the handler can control connection and transaction boundaries explicitly.
/// </summary>
public interface INonTransactionalCommand
{
}
