// Copyright © Erickson Lopez. MIT License.
using System;
using System.Data;
using System.Diagnostics.CodeAnalysis;
using System.Threading;

namespace EricksonLopez.Transaction.Dapper.Internal;

/// <summary>
/// Wraps an <see cref="IDataReader"/> so that a linked <see cref="CancellationTokenSource"/> remains active
/// for the full streaming lifetime of the reader and is disposed deterministically when the reader is closed or disposed.
/// </summary>
internal sealed class LinkedTokenDataReader : IDataReader
{
    private readonly IDataReader _inner;
    private CancellationTokenSource? _linkedCts;

    public LinkedTokenDataReader(IDataReader inner, CancellationTokenSource linkedCts)
    {
        _inner = inner ?? throw new ArgumentNullException(nameof(inner));
        _linkedCts = linkedCts ?? throw new ArgumentNullException(nameof(linkedCts));
    }

    public object this[int i] => _inner[i];

    public object this[string name] => _inner[name];

    public int Depth => _inner.Depth;

    public bool IsClosed => _inner.IsClosed;

    public int RecordsAffected => _inner.RecordsAffected;

    public int FieldCount => _inner.FieldCount;

    public void Close()
    {
        try
        {
            _inner.Close();
        }
        finally
        {
            Interlocked.Exchange(ref _linkedCts, null)?.Dispose();
        }
    }

    public void Dispose()
    {
        try
        {
            _inner.Dispose();
        }
        finally
        {
            Interlocked.Exchange(ref _linkedCts, null)?.Dispose();
        }
    }

    public bool GetBoolean(int i) => _inner.GetBoolean(i);
    public byte GetByte(int i) => _inner.GetByte(i);
    public long GetBytes(int i, long fieldOffset, byte[]? buffer, int bufferoffset, int length) => _inner.GetBytes(i, fieldOffset, buffer, bufferoffset, length);
    public char GetChar(int i) => _inner.GetChar(i);
    public long GetChars(int i, long fieldoffset, char[]? buffer, int bufferoffset, int length) => _inner.GetChars(i, fieldoffset, buffer, bufferoffset, length);
    public IDataReader GetData(int i) => _inner.GetData(i);
    public string GetDataTypeName(int i) => _inner.GetDataTypeName(i);
    public DateTime GetDateTime(int i) => _inner.GetDateTime(i);
    public decimal GetDecimal(int i) => _inner.GetDecimal(i);
    public double GetDouble(int i) => _inner.GetDouble(i);
    [return: DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicFields | DynamicallyAccessedMemberTypes.PublicProperties)]
    public Type GetFieldType(int i) => _inner.GetFieldType(i);
    public float GetFloat(int i) => _inner.GetFloat(i);
    public Guid GetGuid(int i) => _inner.GetGuid(i);
    public short GetInt16(int i) => _inner.GetInt16(i);
    public int GetInt32(int i) => _inner.GetInt32(i);
    public long GetInt64(int i) => _inner.GetInt64(i);
    public string GetName(int i) => _inner.GetName(i);
    public int GetOrdinal(string name) => _inner.GetOrdinal(name);
    public DataTable? GetSchemaTable() => _inner.GetSchemaTable();
    public string GetString(int i) => _inner.GetString(i);
    public object GetValue(int i) => _inner.GetValue(i);
    public int GetValues(object[] values) => _inner.GetValues(values);
    public bool IsDBNull(int i) => _inner.IsDBNull(i);
    public bool NextResult() => _inner.NextResult();
    public bool Read() => _inner.Read();
}
