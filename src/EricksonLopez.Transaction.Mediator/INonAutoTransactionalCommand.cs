// Copyright © Erickson Lopez. MIT License.

namespace EricksonLopez.Transaction.Mediator;

/// <summary>
/// Defines a marker interface for commands that perform external HTTP calls or CPU-heavy cryptographic operations
/// prior to opening an explicit database transaction, opting out of automatic pipeline transaction wrapping.
/// </summary>
public interface INonAutoTransactionalCommand : INonTransactionalCommand
{
}
