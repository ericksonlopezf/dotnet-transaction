// Copyright © Erickson Lopez. MIT License.
using System;

namespace EricksonLopez.Transaction.Exceptions;

/// <summary>
/// Represents an exception thrown when the database transaction was committed successfully,
/// but one or more post-commit hooks failed during execution.
/// </summary>
/// <remarks>
/// <para>
/// Architectural Invariant:
/// When this exception is thrown, the underlying physical database transaction has already been committed
/// durably to disk. Application compensation logic must not attempt to rollback the database transaction,
/// as the database state is irrevocably committed.
/// </para>
/// </remarks>
public sealed class TransactionPostCommitException : TransactionException
{
    /// <summary>
    /// Creates a post-commit hook failure exception describing why post-commit compensation or dispatch failed after durable commit.
    /// </summary>
    /// <param name="message">Diagnostic description of the post-commit hook failure.</param>
    public TransactionPostCommitException(string message)
        : base(message)
    {
    }

    /// <summary>
    /// Creates a post-commit hook failure exception wrapping the underlying hook exception while preserving durable commit semantics.
    /// </summary>
    /// <param name="message">Diagnostic description of the post-commit hook failure.</param>
    /// <param name="innerException">Original exception thrown by the failing post-commit hook.</param>
    public TransactionPostCommitException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
