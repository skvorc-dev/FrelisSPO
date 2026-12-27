using System.Globalization;
using Frelis.SPO.Abstractions.Data;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Core.Diagnostics;

namespace Frelis.SPO.Core.ObjectSpace;

// Read-only view materialization and keyed reads (card P1.F19.3, D-100): every row produces a fresh, untracked instance through the
// generated ISpoRowReader delegate, with no identity map, no tracking and no load hooks.
internal sealed partial class SpoObjectSpace
{
    private async Task<List<T>> LoadViewsAsync<T>(bool async, EntityInfo info, SpoQuery query, CancellationToken ct)
    {
        var withCompany = NeedsRowCompanyForReadAudit(info) && query.Columns is null && query.Grouping is null;
        var scoped = withCompany ? rowScope.QueryWithCompany(query) : rowScope.Query(query);
        var found = async ? await connection.QueryAsync(scoped, ct) : connection.Query(scoped);
        var results = MaterializeViews<T>(info, found, rowScope.Grants?.Of(info)?.ReadDenied);
        if (withCompany)
            for (var i = 0; i < results.Count; i++)
                if (results[i] is { } item && found[i][^1] is Guid company)
                    CompaniesW.AddOrUpdate(item, company);
        return results;
    }

    private static List<T> MaterializeViews<T>(EntityInfo info, IReadOnlyList<IReadOnlyList<object?>> rows, bool[]? denied = null)
    {
        var results = new List<T>(rows.Count);
        var reader = new BoxedRowReader(denied);
        var read = info.ViewRead!;
        for (var i = 0; i < rows.Count; i++)
        {
            reader.Reset(rows[i]);
            results.Add((T)read(reader));
        }
        return results;
    }

    private object MaterializeView(EntityInfo info, IReadOnlyList<object?> row)
    {
        var reader = new BoxedRowReader(rowScope.Grants?.Of(info)?.ReadDenied);
        reader.Reset(row);
        return info.ViewRead!(reader);
    }

    private async ValueTask<T?> ReadViewByKeyAsync<T>(bool async, EntityInfo info, SpoKeyValue key, CancellationToken ct) where T : class
    {
        CheckLink();
        if (inMemorySpace && parent is null)
            return null;
        TraceAs(SpoTraceOperation.Get, info);
        RefuseRemote("GetObjectByKey");
        rowScope.Grants?.RefuseView(info);
        IReadOnlyList<object?>? read;
        Guid? loadedCompany = null;
        if (NeedsRowCompanyForReadAudit(info))
            (read, loadedCompany) = async ? await rowScope.ReadRowWithCompanyAsync(connection, info.Table, key, ct) : rowScope.ReadRowWithCompany(connection, info.Table, key);
        else
            read = async ? await rowScope.ReadRowAsync(connection, info.Table, key, ct) : rowScope.ReadRow(connection, info.Table, key);
        if (read is null)
            return null;
        if (AuditsReads(info) && Audit.AuditEntryBuilder.KeyTextOf([.. key.Values], key.Count) is { } keyText)
            await RecordSingleRowReadAuditAsync(async, info, "get-by-key", keyText, loadedCompany, ct);
        return (T)MaterializeView(info, read);
    }

    // Adapts a boxed row (IReadOnlyList<object?>) to the generated ISpoRowReader delegate of a view.
    // When a view column is withheld by field access (selected as NULL), returns default so the row still materializes cleanly.
    private sealed class BoxedRowReader(bool[]? denied) : ISpoRowReader
    {
        private IReadOnlyList<object?> row = [];

        public void Reset(IReadOnlyList<object?> values) => row = values;

        private bool WithheldNull(int slot) => denied is not null && (uint)slot < (uint)denied.Length && denied[slot] && IsNull(slot);

        public bool IsPresent(int slot) => (uint)slot < (uint)row.Count;

        public bool IsNull(int slot) => row[slot] is null or DBNull;

        public Guid GetGuid(int slot) => WithheldNull(slot) ? default : (Guid)row[slot]!;

        public short GetInt16(int slot) => WithheldNull(slot) ? default : Convert.ToInt16(row[slot]!, CultureInfo.InvariantCulture);

        public int GetInt32(int slot) => WithheldNull(slot) ? default : Convert.ToInt32(row[slot]!, CultureInfo.InvariantCulture);

        public long GetInt64(int slot) => WithheldNull(slot) ? default : Convert.ToInt64(row[slot]!, CultureInfo.InvariantCulture);

        public double GetDouble(int slot) => WithheldNull(slot) ? default : Convert.ToDouble(row[slot]!, CultureInfo.InvariantCulture);

        public float GetSingle(int slot) => WithheldNull(slot) ? default : Convert.ToSingle(row[slot]!, CultureInfo.InvariantCulture);

        public decimal GetDecimal(int slot) => WithheldNull(slot) ? default : Convert.ToDecimal(row[slot]!, CultureInfo.InvariantCulture);

        public bool GetBoolean(int slot) => WithheldNull(slot) ? default : Convert.ToBoolean(row[slot]!, CultureInfo.InvariantCulture);

        public byte GetByte(int slot) => WithheldNull(slot) ? default : Convert.ToByte(row[slot]!, CultureInfo.InvariantCulture);

        public DateTime GetDateTime(int slot) => WithheldNull(slot) ? default : (DateTime)row[slot]!;

        public DateTimeOffset GetDateTimeOffset(int slot) => WithheldNull(slot) ? default : (DateTimeOffset)row[slot]!;

        public DateOnly GetDateOnly(int slot) => WithheldNull(slot) ? default : (DateOnly)row[slot]!;

        public TimeOnly GetTimeOnly(int slot) => WithheldNull(slot) ? default : (TimeOnly)row[slot]!;

        public string GetString(int slot) => WithheldNull(slot) ? string.Empty : (string)row[slot]!;

        public byte[] GetBytes(int slot) => WithheldNull(slot) ? [] : (byte[])row[slot]!;

        public TEnum GetEnum<TEnum>(int slot) where TEnum : struct, Enum
        {
            if (WithheldNull(slot))
                return default;
            var value = row[slot]!;
            if (value is TEnum typed)
                return typed;
            var underlying = Enum.GetUnderlyingType(typeof(TEnum));
            return (TEnum)Enum.ToObject(typeof(TEnum), Convert.ChangeType(value, underlying, CultureInfo.InvariantCulture));
        }
    }
}
