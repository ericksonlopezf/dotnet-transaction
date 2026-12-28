// Copyright © Erickson Lopez. MIT License.
using System;
using EricksonLopez.Mediator;

namespace EricksonLopez.Transaction.Mediator.Tests;

public sealed record TestConditionalCommitCommand(string Payload)
    : ICommand<EricksonLopez.Result.Result>, IConditionalCommitCommand<EricksonLopez.Result.Result>
{
    public bool ShouldCommit(EricksonLopez.Result.Result response) =>
        response.IsFailure && string.Equals(response.Error.Code, "Auth.TokenTheftDetected", StringComparison.Ordinal);
}
