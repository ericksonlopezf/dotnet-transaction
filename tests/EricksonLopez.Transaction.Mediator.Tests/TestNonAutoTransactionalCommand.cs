// Copyright © Erickson Lopez. MIT License.
using EricksonLopez.Mediator;
using EricksonLopez.Result;

namespace EricksonLopez.Transaction.Mediator.Tests;

public sealed record TestNonAutoTransactionalCommand(string Payload)
    : ICommand<EricksonLopez.Result.Result>, INonAutoTransactionalCommand;
