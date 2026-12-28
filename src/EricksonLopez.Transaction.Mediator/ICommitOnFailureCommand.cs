// Copyright © Erickson Lopez. MIT License.

namespace EricksonLopez.Transaction.Mediator;

/// <summary>
/// Defines a marker interface instructing <see cref="TransactionPipelineBehavior{TRequest, TResponse}"/> to commit the
/// ambient transaction even when the handler returns a functional failure outcome (provided the transaction
/// was not marked rollback-only and did not throw an unhandled exception).
/// </summary>
public interface ICommitOnFailureCommand
{
}
