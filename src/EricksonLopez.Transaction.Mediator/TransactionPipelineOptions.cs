// Copyright © Erickson Lopez. MIT License.

namespace EricksonLopez.Transaction.Mediator;

/// <summary>
/// Configures global pipeline behavior defaults for <see cref="TransactionPipelineBehavior{TRequest, TResponse}"/>.
/// </summary>
public sealed class TransactionPipelineOptions
{
    /// <summary>
    /// Gets or sets a value indicating whether commands without explicit <see cref="ITransactionalCommandOptions"/>
    /// defer physical database connection and <c>BEGIN TRANSACTION</c> acquisition until first SQL execution.
    /// </summary>
    /// <value><see langword="true"/> to defer connection and transaction acquisition; otherwise, <see langword="false"/>. The default value is <see langword="false"/>.</value>
    public bool DeferAcquisitionByDefault { get; set; }
}
