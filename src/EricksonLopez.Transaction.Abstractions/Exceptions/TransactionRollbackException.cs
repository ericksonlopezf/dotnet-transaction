// Copyright © Erickson Lopez. MIT License.
using System;

namespace EricksonLopez.Transaction.Exceptions;

/// <summary>
/// Represents an exception thrown when a rollback operation fails explicitly during transaction teardown.
/// </summary>
public sealed class TransactionRollbackException : TransactionException
{
    /// <summary>
    /// Creates a rollback failure exception describing why transaction teardown failed.
    /// </summary>
    /// <param name="message">Diagnostic description of the rollback failure.</param>
    public TransactionRollbackException(string message)
        : base(message)
    {
    }

    /// <summary>
    /// Creates a rollback failure exception wrapping the underlying database provider exception.
    /// </summary>
    /// <param name="message">Diagnostic description of the rollback failure.</param>
    /// <param name="innerException">Underlying provider exception raised during rollback.</param>
    public TransactionRollbackException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
