// Copyright © Erickson Lopez. MIT License.

namespace EricksonLopez.Transaction.Mediator;

/// <summary>
/// Defines a contract allowing a command to evaluate its functional response and decide whether the transaction should commit
/// despite <c>Result.IsFailure</c> (for example, committing security revocations on <c>TOKEN_THEFT_DETECTED</c>
/// while rolling back on ordinary validation failures).
/// </summary>
/// <typeparam name="TResponse">The response type returned by the command handler.</typeparam>
public interface IConditionalCommitCommand<in TResponse>
{
    /// <summary>
    /// Determines whether the transaction should be committed for the specified functional failure response.
    /// </summary>
    /// <param name="response">The response returned by the handler.</param>
    /// <returns><see langword="true"/> to commit the transaction; <see langword="false"/> to roll back.</returns>
    bool ShouldCommit(TResponse response);
}
