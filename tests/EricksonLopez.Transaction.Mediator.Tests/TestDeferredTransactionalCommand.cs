// Copyright © Erickson Lopez. MIT License.
using EricksonLopez.Mediator;

namespace EricksonLopez.Transaction.Mediator.Tests;

public sealed record TestDeferredTransactionalCommand(string Payload)
    : ICommand<EricksonLopez.Result.Result>, IDeferredTransactionalCommand;
