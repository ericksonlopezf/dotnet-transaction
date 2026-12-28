// Copyright © Erickson Lopez. MIT License.
using System.Threading.Tasks;
using AwesomeAssertions;
using Xunit;

namespace EricksonLopez.Transaction.Testing.Tests;

public sealed class FakeAutonomousTransactionRunnerTests
{
    [Fact]
    public async Task ExecuteAsync_CommitsAutonomousTransactionWhileOuterFakeTransactionRollsBack()
    {
        var manager = new FakeTransactionManager();
        var runner = new FakeAutonomousTransactionRunner(manager);

        await using (ITransaction outer = await manager.BeginAsync())
        {
            ITransactionContext outerContext = outer.Context;

            int recorded = await runner.ExecuteAsync((ctx, _) =>
            {
                ctx.Should().NotBeSameAs(outerContext);
                manager.CurrentContext.Should().BeSameAs(ctx);
                return Task.FromResult(5);
            });

            recorded.Should().Be(5);
            manager.CurrentContext.Should().BeSameAs(outerContext);

            await outer.RollbackAsync();
        }

        manager.StartedTransactions.Should().ContainSingle();
        manager.StartedTransactions[0].RollbackCount.Should().Be(1);
        manager.StartedTransactions[0].CommitCount.Should().Be(0);
        manager.StartedTransactions[0].State.Should().Be(TransactionState.RolledBack);

        runner.AutonomousTransactions.Should().ContainSingle();
        runner.AutonomousTransactions[0].CommitCount.Should().Be(1);
        runner.AutonomousTransactions[0].RollbackCount.Should().Be(0);
        runner.AutonomousTransactions[0].State.Should().Be(TransactionState.Committed);
    }
}
