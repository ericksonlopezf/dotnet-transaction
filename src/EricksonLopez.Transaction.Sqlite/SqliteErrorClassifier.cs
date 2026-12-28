// Copyright © Erickson Lopez. MIT License.
using System;
using EricksonLopez.Transaction.Exceptions;
using Microsoft.Data.Sqlite;

namespace EricksonLopez.Transaction.Sqlite;

/// <summary>
/// Provides classification methods for SQLite error codes, database busy conditions, and lock conflicts.
/// </summary>
public static class SqliteErrorClassifier
{
    private const int SqliteBusy = 5;       // SQLITE_BUSY: The database file is locked
    private const int SqliteLocked = 6;     // SQLITE_LOCKED: A table in the database is locked

    /// <summary>
    /// Determines whether the specified exception represents a SQLite busy or locked condition.
    /// </summary>
    /// <param name="exception">The exception to inspect, or <see langword="null"/>.</param>
    /// <returns><see langword="true"/> if the exception represents a busy or locked state; otherwise, <see langword="false"/>.</returns>
    public static bool IsBusyOrLocked(Exception? exception)
    {
        if (exception is null)
        {
            return false;
        }

        if (exception is SqliteException sqliteEx &&
            (sqliteEx.SqliteErrorCode == SqliteBusy || sqliteEx.SqliteErrorCode == SqliteLocked))
        {
            return true;
        }

        return exception.InnerException is not null && IsBusyOrLocked(exception.InnerException);
    }

    /// <summary>
    /// Determines whether the specified exception represents a transient failure suitable for retry.
    /// </summary>
    /// <remarks>
    /// Never classifies <see cref="TransactionCommitException"/> with <see cref="TransactionCommitException.IsAmbiguous"/> == <see langword="true"/>
    /// or <see cref="TransactionPostCommitException"/> as transient, preventing blind retries after a commit was already dispatched.
    /// </remarks>
    /// <param name="exception">The exception to inspect, or <see langword="null"/>.</param>
    /// <returns><see langword="true"/> if the exception represents a transient failure; otherwise, <see langword="false"/>.</returns>
    public static bool IsTransient(Exception? exception)
    {
        if (exception is null || IsNonRetriableTransactionOutcome(exception))
        {
            return false;
        }

        return IsTransientCore(exception);
    }

    private static bool IsTransientCore(Exception exception)
    {
        if (IsBusyOrLocked(exception))
        {
            return true;
        }

        if (exception is TimeoutException)
        {
            return true;
        }

        return exception.InnerException is not null && IsTransientCore(exception.InnerException);
    }

    private static bool IsNonRetriableTransactionOutcome(Exception? exception)
    {
        while (exception is not null)
        {
            if (exception is TransactionCommitException { IsAmbiguous: true } ||
                exception is TransactionPostCommitException)
            {
                return true;
            }

            if (exception is AggregateException aggregate)
            {
                foreach (Exception inner in aggregate.InnerExceptions)
                {
                    if (IsNonRetriableTransactionOutcome(inner))
                    {
                        return true;
                    }
                }
            }

            exception = exception.InnerException;
        }

        return false;
    }
}
