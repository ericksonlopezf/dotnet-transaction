// Copyright © Erickson Lopez. MIT License.
using System.Linq;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Testing;
using Microsoft.CodeAnalysis.Testing;
using Xunit;

namespace EricksonLopez.Transaction.Analyzers.Tests;

public sealed class ConnectionManipulationAnalyzerEdgeTests
{
    [Fact]
    public void SupportedDiagnostics_ShouldExposeCanonicalElt001Metadata()
    {
        var analyzer = new ConnectionManipulationAnalyzer();
        DiagnosticDescriptor descriptor = Assert.Single(analyzer.SupportedDiagnostics);

        Assert.Equal("ELT001", descriptor.Id);
        Assert.Equal("Usage", descriptor.Category);
        Assert.Equal(DiagnosticSeverity.Error, descriptor.DefaultSeverity);
        Assert.True(descriptor.IsEnabledByDefault);
        Assert.Equal("Direct manipulation of context-managed DbConnection or DbTransaction", descriptor.Title.ToString());
        Assert.Equal("Do not invoke '{0}' on a context-managed Connection or Transaction. This corrupts the transaction state machine.", descriptor.MessageFormat.ToString());
        Assert.Equal("Avoid manipulating the physical connection or transaction lifecycle manually (Open, Close, Dispose, ChangeDatabase, BeginTransaction, Commit, Rollback) when managed by TransactionManager.", descriptor.Description.ToString());
    }

    [Fact]
    public async Task NestedConditionalAccessDepthFourAliasAndAsExpression_ShouldReportElt001()
    {
        string test = @"
using System.Data.Common;
using System.Threading.Tasks;
using EricksonLopez.Transaction;

namespace TestNamespace
{
    class TestClass
    {
        public async Task TestMethod(ITransactionContext? context, IDeferredTransactionContext? deferred, ConcreteCtx concrete)
        {
            context?.Connection?.{|#0:Close|}();
            (context!.Connection as DbConnection)?.{|#1:Close|}();
            await using var txAlias = {|#2:context.Transaction|};
            deferred?.ActiveConnection?.{|#3:CloseAsync|}();
            deferred?.ActiveTransaction?.{|#4:Commit|}();
            concrete.Connection.{|#5:Open|}();
            await concrete.Connection.{|#6:OpenAsync|}();
            concrete.Connection.{|#7:ChangeDatabase|}(""db"");
            await concrete.Connection.{|#8:ChangeDatabaseAsync|}(""db"");
            DbConnection assigned;
            assigned = concrete.Connection;
            assigned.{|#9:BeginTransaction|}();
            using (DbConnection u = {|#10:concrete.Connection|}) { }
            var d1 = concrete.Connection;
            var d2 = d1;
            var d3 = d2;
            var d4 = d3;
            d4.{|#11:Close|}();
            (context?.Connection)?.{|#12:Close|}();
        }
    }

    class ConcreteCtx : ITransactionContext
    {
        public DbConnection Connection => null!;
        public DbTransaction Transaction => null!;
        public int Tag => 0;
    }
}
" + GetStubs();

        DiagnosticResult[] expected =
        [
            new DiagnosticResult("ELT001", DiagnosticSeverity.Error).WithLocation(0).WithArguments("Close"),
            new DiagnosticResult("ELT001", DiagnosticSeverity.Error).WithLocation(1).WithArguments("Close"),
            new DiagnosticResult("ELT001", DiagnosticSeverity.Error).WithLocation(2).WithArguments("DisposeAsync"),
            new DiagnosticResult("ELT001", DiagnosticSeverity.Error).WithLocation(3).WithArguments("CloseAsync"),
            new DiagnosticResult("ELT001", DiagnosticSeverity.Error).WithLocation(4).WithArguments("Commit"),
            new DiagnosticResult("ELT001", DiagnosticSeverity.Error).WithLocation(5).WithArguments("Open"),
            new DiagnosticResult("ELT001", DiagnosticSeverity.Error).WithLocation(6).WithArguments("OpenAsync"),
            new DiagnosticResult("ELT001", DiagnosticSeverity.Error).WithLocation(7).WithArguments("ChangeDatabase"),
            new DiagnosticResult("ELT001", DiagnosticSeverity.Error).WithLocation(8).WithArguments("ChangeDatabaseAsync"),
            new DiagnosticResult("ELT001", DiagnosticSeverity.Error).WithLocation(9).WithArguments("BeginTransaction"),
            new DiagnosticResult("ELT001", DiagnosticSeverity.Error).WithLocation(10).WithArguments("Dispose"),
            new DiagnosticResult("ELT001", DiagnosticSeverity.Error).WithLocation(11).WithArguments("Close"),
            new DiagnosticResult("ELT001", DiagnosticSeverity.Error).WithLocation(12).WithArguments("Close")
        ];

        await CSharpAnalyzerVerifier<ConnectionManipulationAnalyzer, DefaultVerifier>.VerifyAnalyzerAsync(test, expected);
    }

    [Fact]
    public async Task DeepAliasChainForeignContextSameNamespaceNonContextAndStandaloneTransaction_ShouldNotReportDiagnostic()
    {
        string test = @"
using System.Data.Common;
using EricksonLopez.Transaction;

namespace ForeignVendor
{
    public interface ITransactionContext
    {
        System.Data.Common.DbConnection Connection { get; }
        int Tag { get; }
    }
}

namespace EricksonLopez.Transaction
{
    public class NonContextResourceHolder
    {
        public System.Data.Common.DbConnection Connection => null!;
        public System.Data.Common.DbTransaction Transaction => null!;
    }
}

namespace TestNamespace
{
    class TestClass
    {
        public void TestMethod(
            ITransactionContext? context,
            ForeignVendor.ITransactionContext foreign,
            EricksonLopez.Transaction.NonContextResourceHolder sameNsHolder,
            DbConnection standalone,
            DbTransaction standaloneTx)
        {
            var a1 = context!.Connection;
            var a2 = a1;
            var a3 = a2;
            var a4 = a3;
            var a5 = a4;
            a5.Close();

            DbConnection localConn;
            localConn = standalone;
            localConn.Close();
            localConn = context.Connection;

            standaloneTx.Commit();
            standaloneTx.Rollback();
            sameNsHolder.Connection.Close();
            sameNsHolder.Transaction.Commit();

            foreign.Connection.Close();
            var str = context?.Connection?.ToString();
            var tagStr = context!.Tag.ToString();
        }
    }
}
" + GetStubs();

        await CSharpAnalyzerVerifier<ConnectionManipulationAnalyzer, DefaultVerifier>.VerifyAnalyzerAsync(test);
    }

    private static string GetStubs()
    {
        return @"
namespace System.Data.Common
{
    public abstract class DbConnection : System.IDisposable, System.IAsyncDisposable
    {
        public virtual void Open() { }
        public virtual System.Threading.Tasks.Task OpenAsync() => System.Threading.Tasks.Task.CompletedTask;
        public virtual void Close() { }
        public virtual System.Threading.Tasks.Task CloseAsync() => System.Threading.Tasks.Task.CompletedTask;
        public virtual void ChangeDatabase(string db) { }
        public virtual System.Threading.Tasks.Task ChangeDatabaseAsync(string db) => System.Threading.Tasks.Task.CompletedTask;
        public virtual DbTransaction BeginTransaction() => null!;
        public virtual void Dispose() { }
        public virtual System.Threading.Tasks.ValueTask DisposeAsync() => default;
    }

    public abstract class DbTransaction : System.IDisposable, System.IAsyncDisposable
    {
        public virtual void Commit() { }
        public virtual System.Threading.Tasks.Task CommitAsync() => System.Threading.Tasks.Task.CompletedTask;
        public virtual void Rollback() { }
        public virtual System.Threading.Tasks.Task RollbackAsync() => System.Threading.Tasks.Task.CompletedTask;
        public virtual void Dispose() { }
        public virtual System.Threading.Tasks.ValueTask DisposeAsync() => default;
    }
}

namespace EricksonLopez.Transaction
{
    public interface ITransactionContext
    {
        System.Data.Common.DbConnection Connection { get; }
        System.Data.Common.DbTransaction Transaction { get; }
        int Tag { get; }
    }

    public interface IDeferredTransactionContext : ITransactionContext
    {
        System.Data.Common.DbConnection? ActiveConnection { get; }
        System.Data.Common.DbTransaction? ActiveTransaction { get; }
    }
}";
    }
}
