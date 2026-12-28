// Copyright © Erickson Lopez. MIT License.
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Data;
using System.Data.Common;
using System.Diagnostics.CodeAnalysis;
using System.Threading;
using System.Threading.Tasks;

namespace EricksonLopez.Transaction.Tests;

internal sealed class MvccSimulatedConnection : DbConnection
{
    private readonly ConcurrentQueue<string> _committedLedger;
    private ConnectionState _state = ConnectionState.Closed;
    private MvccSimulatedTransaction? _activeTransaction;

    public MvccSimulatedConnection(ConcurrentQueue<string> committedLedger)
    {
        _committedLedger = committedLedger;
    }

    [AllowNull]
    public override string ConnectionString { get; set; } = string.Empty;

    public override string Database => "MvccTestDb";

    public override string DataSource => "localhost";

    public override string ServerVersion => "16.0";

    public override ConnectionState State => _state;

    public override void ChangeDatabase(string databaseName) { }

    public override void Close() => _state = ConnectionState.Closed;

    public override void Open() => _state = ConnectionState.Open;

    public override Task OpenAsync(CancellationToken cancellationToken)
    {
        _state = ConnectionState.Open;
        return Task.CompletedTask;
    }

    protected override DbTransaction BeginDbTransaction(IsolationLevel isolationLevel)
    {
        _activeTransaction = new MvccSimulatedTransaction(this, isolationLevel, _committedLedger);
        return _activeTransaction;
    }

    protected override DbCommand CreateDbCommand() => new MvccSimulatedCommand(this);

    private sealed class MvccSimulatedTransaction : DbTransaction
    {
        private readonly MvccSimulatedConnection _connection;
        private readonly IsolationLevel _isolationLevel;
        private readonly ConcurrentQueue<string> _committedLedger;
        private readonly List<string> _stagedStatements = new();

        public MvccSimulatedTransaction(
            MvccSimulatedConnection connection,
            IsolationLevel isolationLevel,
            ConcurrentQueue<string> committedLedger)
        {
            _connection = connection;
            _isolationLevel = isolationLevel;
            _committedLedger = committedLedger;
        }

        public override IsolationLevel IsolationLevel => _isolationLevel;

        protected override DbConnection DbConnection => _connection;

        public void StageWrite(string commandText) => _stagedStatements.Add(commandText);

        public override void Commit()
        {
            foreach (string sql in _stagedStatements)
            {
                _committedLedger.Enqueue(sql);
            }

            _stagedStatements.Clear();
        }

        public override Task CommitAsync(CancellationToken cancellationToken = default)
        {
            Commit();
            return Task.CompletedTask;
        }

        public override void Rollback() => _stagedStatements.Clear();

        public override Task RollbackAsync(CancellationToken cancellationToken = default)
        {
            Rollback();
            return Task.CompletedTask;
        }
    }

    private sealed class MvccSimulatedCommand : DbCommand
    {
        public MvccSimulatedCommand(DbConnection connection)
        {
            DbConnection = connection;
        }

        [AllowNull]
        public override string CommandText { get; set; } = string.Empty;

        public override int CommandTimeout { get; set; }

        public override CommandType CommandType { get; set; }

        public override bool DesignTimeVisible { get; set; }

        public override UpdateRowSource UpdatedRowSource { get; set; }

        protected override DbConnection? DbConnection { get; set; }

        protected override DbParameterCollection DbParameterCollection { get; } = new EmptyParameterCollection();

        protected override DbTransaction? DbTransaction { get; set; }

        public override void Cancel() { }

        public override int ExecuteNonQuery()
        {
            if (DbTransaction is MvccSimulatedTransaction tx)
            {
                tx.StageWrite(CommandText);
            }
            else if (DbConnection is MvccSimulatedConnection conn)
            {
                conn._committedLedger.Enqueue(CommandText);
            }

            return 1;
        }

        public override Task<int> ExecuteNonQueryAsync(CancellationToken cancellationToken) =>
            Task.FromResult(ExecuteNonQuery());

        public override object? ExecuteScalar() => 1;

        public override void Prepare() { }

        protected override DbParameter CreateDbParameter() => throw new System.NotSupportedException();

        protected override DbDataReader ExecuteDbDataReader(CommandBehavior behavior) => throw new System.NotSupportedException();
    }

    private sealed class EmptyParameterCollection : DbParameterCollection
    {
        public override int Count => 0;
        public override object SyncRoot => this;
        public override int Add(object value) => 0;
        public override void AddRange(System.Array values) { }
        public override void Clear() { }
        public override bool Contains(object value) => false;
        public override bool Contains(string value) => false;
        public override void CopyTo(System.Array array, int index) { }
        public override System.Collections.IEnumerator GetEnumerator() => System.Array.Empty<object>().GetEnumerator();
        public override int IndexOf(object value) => -1;
        public override int IndexOf(string parameterName) => -1;
        public override void Insert(int index, object value) { }
        public override void Remove(object value) { }
        public override void RemoveAt(int index) { }
        public override void RemoveAt(string parameterName) { }
        protected override DbParameter GetParameter(int index) => throw new System.ArgumentOutOfRangeException(nameof(index));
        protected override DbParameter GetParameter(string parameterName) => throw new System.ArgumentOutOfRangeException(nameof(parameterName));
        protected override void SetParameter(int index, DbParameter value) { }
        protected override void SetParameter(string parameterName, DbParameter value) { }
    }
}
