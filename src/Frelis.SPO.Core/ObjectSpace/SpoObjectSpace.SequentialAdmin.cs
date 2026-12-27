using System.Globalization;
using System.Linq.Expressions;
using Frelis.SPO.Abstractions.Audit;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Providers;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Diagnostics;
using Frelis.SPO.Core.Resources;
using Frelis.SPO.Core.Schema;

namespace Frelis.SPO.Core.ObjectSpace;

// The administrative calls of sequential numbers (D-87, card P1.F8.4): start a series at a number, accept supplied numbers,
// compare the counters with the stored numbers and repair them. A counter only ever moves upward.
internal sealed partial class SpoObjectSpace
{
    // How many scopes of AcceptSuppliedNumbers are open on this ObjectSpace.
    private int suppliedNumbers;

    public IDisposable AcceptSuppliedNumbers()
    {
        RefuseRemote("AcceptSuppliedNumbers");
        RefuseNested("AcceptSuppliedNumbers");
        ObjectDisposedException.ThrowIf(disposed, this);
        suppliedNumbers++;
        return new SuppliedNumbersScope(this);
    }

    private sealed class SuppliedNumbersScope(SpoObjectSpace owner) : IDisposable
    {
        private bool ended;

        public void Dispose()
        {
            if (ended)
                return;
            ended = true;
            owner.suppliedNumbers--;
        }
    }

    public void SetNextNumber(SpoSeries series, long next) => SetNextNumberCoreAsync(false, series, next, default).GetAwaiter().GetResult();

    public Task SetNextNumberAsync(SpoSeries series, long next, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return SetNextNumberCoreAsync(true, series, next, cancellationToken);
    }

    private async Task SetNextNumberCoreAsync(bool async, SpoSeries series, long next, CancellationToken ct)
    {
        RefuseRemote("SetNextNumber");
        RefuseNested("SetNextNumber");
        ArgumentNullException.ThrowIfNull(series);
        ArgumentOutOfRangeException.ThrowIfLessThan(next, 1);
        var nested = Enter(CallKind.Change, "SetNextNumber");
        try
        {
            ct = await BeginCommitCallAsync(nested, ct, async, "SetNextNumberAsync").ConfigureAwait(false);
            await EnsureOpenAsync(async, ct);
            var info = model.FindEntity(series.EntityId.Value);
            var sequential = info is { IsUsable: true } ? info.Sequentials.FirstOrDefault(s => s.Property.Number == series.FieldNumber) : null;
            if (info is null || sequential is null)
                throw new ArgumentException(
                    CoreMessages.ObjectSpaceNotSequential(info?.Metadata.ClrName ?? series.EntityId.Value.ToString("D"), series.FieldNumber.ToString(CultureInfo.InvariantCulture)), nameof(series));
            CheckNumberAdministration(info);
            if ((Nullable.GetUnderlyingType(sequential.Property.ClrType) ?? sequential.Property.ClrType) == typeof(int))
                ArgumentOutOfRangeException.ThrowIfGreaterThan(next, int.MaxValue);
            // One value per series field, of that field's own type: the key is built from them exactly as a save builds it.
            if (series.Values.Count != sequential.SeriesColumns.Count)
                throw new ArgumentException(CoreMessages.ObjectSpaceSeriesValuesMismatch(info.Metadata.ClrName, sequential.Property.ClrName), nameof(series));
            for (var i = 0; i < series.Values.Count; i++)
                if (series.Values[i].GetType() != info.PropertyAt(sequential.SeriesColumns[i]).ClrType)
                    throw new ArgumentException(CoreMessages.ObjectSpaceSeriesValuesMismatch(info.Metadata.ClrName, sequential.Property.ClrName), nameof(series));

            var request = NumberRequest(info, sequential, series.Values, count: 0) with { Floor = next, Exact = true };
            var set = await RunNumberRequestsAsync(async, info, [request], ct);
            if (set[0] == 0)
                throw new SpoObjectSpaceException(
                    SpoObjectSpaceException.SequentialSeriesPast, CoreMessages.ObjectSpaceSequentialSeriesPast(info.Metadata.ClrName, sequential.Property.ClrName));
        }
        catch (SpoObjectSpaceException denied) when (denied.NumberAdministrationEntity is not null)
        {
            await RecordNumberDenialAsync(async, denied).ConfigureAwait(false);
            throw;
        }
        catch (Exception failure) when (LockError(failure) is { } locked)
        {
            throw locked; // D-86: the provider's lock error as the typed one
        }
        finally
        {
            Leave(nested);
        }
    }

    // Card P1.F10.11: with security on (tenant mode, company mode or a write gate), an administrative number call of an ObjectSpace that
    // is not a system ObjectSpace needs every write gate to allow it, and at least one gate. The series stay the ObjectSpace's own.
    private void CheckNumberAdministration(EntityInfo info)
    {
        if (!MayAdministerNumbers(info))
            throw NumberAdministrationDenied(info);
    }

    private bool MayAdministerNumbers(EntityInfo info)
    {
        if (IsSystem || !(model.TenantMode || model.CompanyMode || model.WriteGates.Count > 0))
            return true;
        var gates = model.WriteGates;
        var allowed = gates.Count > 0;
        for (var i = 0; allowed && i < gates.Count; i++)
            allowed = gates[i].CheckAdministration(info.Metadata, SpoOperation.AdministerNumbers, Context).IsAllowed;
        return allowed;
    }

    private static SpoObjectSpaceException NumberAdministrationDenied(EntityInfo info, bool ofRow = false, Guid? company = null) =>
        new(SpoObjectSpaceException.NumberAdministrationDenied, CoreMessages.ObjectSpaceNumberAdministrationDenied(info.Metadata.ClrName))
        {
            NumberAdministrationEntity = info.Metadata,
            NumberAdministrationOfRow = ofRow,
            NumberAdministrationCompany = company,
        };

    private ValueTask RecordNumberDenialAsync(bool async, SpoObjectSpaceException denied)
    {
        var entity = denied.NumberAdministrationEntity!; // The callers check that the refusal names an entity.
        var companyOwned = model.FindEntity(entity.Id.Value)?.Table.CompanyColumn is not null;
        var company = denied.NumberAdministrationOfRow ? denied.NumberAdministrationCompany : rowScope.CurrentCompany;
        return RecordSecurityAuditAsync(async, SpoAuditKind.Denied, entity, null,
            SpoObjectSpaceException.NumberAdministrationDenied, companyOwned ? company : null,
            allowCompanyFallback: !companyOwned);
    }

    // In company mode the administrative calls work on the series of the current company (D-157, card P1.F10.5a-3): a class that is not
    // company-owned has the empty company; without a current company a company-owned class has no series to work on (SPO1153).
    private Guid? SeriesCompany(EntityInfo info)
    {
        if (!model.CompanyMode)
            return null;
        return info.Table.CompanyColumn is null
            ? RowScope.NoCompany
            : rowScope.CurrentCompany ?? throw new SpoObjectSpaceException(SpoObjectSpaceException.UnscopedStatement, CoreMessages.UnscopedStatement((info.Table.StoredTable ?? info.Table).Name));
    }

    // The counter request of one series, from the values of its series fields as the properties hold them.
    private SpoNumberRequest NumberRequest(EntityInfo info, SequentialColumn sequential, IReadOnlyList<object> values, int count)
    {
        var (numberTable, storedNumber, seriesColumns) = info.NumberColumns(sequential); // card P1.F2b.8b: the table that stores the number
        var series = new SpoColumnValue[seriesColumns.Length];
        for (var i = 0; i < series.Length; i++)
            series[i] = new SpoColumnValue(seriesColumns[i], values[i]);
        var numberColumn = info.Table.Columns[sequential.Column].Name;
        return rowScope.Numbers(new SpoNumberRequest(
            model.SequenceCounters!, // safe: a model with a sequential property has the counter table
            numberTable, storedNumber, series, model.CounterEntityOf(info, sequential.Property.Number), sequential.Property.Number,
            SeriesKey.Build(values, info.Table.Name, numberColumn, SeriesKey.MaxLengthFor(model.TenantMode, model.CompanyMode)), count), SeriesCompany(info));
    }

    // Runs counter statements in the block's transaction when a block runs, otherwise in one transaction of their own.
    private async ValueTask<long[]> RunNumberRequestsAsync(bool async, EntityInfo info, IReadOnlyList<SpoNumberRequest> requests, CancellationToken ct)
    {
        var results = new long[requests.Count];
        if (AuditsNumberAdministration(info))
        {
            await RunWriteAsync(async, async transaction =>
            {
                for (var index = 0; index < requests.Count; index++)
                {
                    var request = requests[index];
                    results[index] = await ChangeAuditedNumberAsync(async, info, transaction, request, request.Exact ? "set-next" : "repair", ct);
                }
                return results.Length;
            }, ct).ConfigureAwait(false);
            return results;
        }

        if (block is { } running)
        {
            for (var i = 0; i < requests.Count; i++)
                results[i] = await RunNumberRequestAsync(async, info, running.Transaction, requests[i], ct);
            return results;
        }

        var transaction = await BeginOwnAsync(async, new SpoTransactionStart(model.LockWait), ct);
        try
        {
            for (var i = 0; i < requests.Count; i++)
                results[i] = await RunNumberRequestAsync(async, info, transaction, requests[i], ct);
            if (async) await transaction.CommitAsync(CancellationToken.None);
            else transaction.Commit();
        }
        finally
        {
            if (async) await transaction.DisposeAsync();
            else transaction.Dispose();
        }
        return results;
    }

    private async ValueTask<long> RunNumberRequestAsync(bool async, EntityInfo info, ISpoTransaction transaction, SpoNumberRequest request, CancellationToken ct)
    {
        Checkpoint(ct); // a statement boundary (D-81)
        TraceAs(SpoTraceOperation.Update, info);
        return async ? await connection.TakeNumbersAsync(transaction, request, ct) : connection.TakeNumbers(transaction, request);
    }

#pragma warning disable RS0026 // D-87: the four forms differ in the type of the number, so no call is ambiguous
    public SpoNumberCheck CheckNumbers<T>(Expression<Func<T, long>> property, bool repair = false) where T : SPOLiteObject =>
        CheckNumbersCoreAsync(false, typeof(T), property, repair, default).GetAwaiter().GetResult();

    public SpoNumberCheck CheckNumbers<T>(Expression<Func<T, long?>> property, bool repair = false) where T : SPOLiteObject =>
        CheckNumbersCoreAsync(false, typeof(T), property, repair, default).GetAwaiter().GetResult();

    public SpoNumberCheck CheckNumbers<T>(Expression<Func<T, int>> property, bool repair = false) where T : SPOLiteObject =>
        CheckNumbersCoreAsync(false, typeof(T), property, repair, default).GetAwaiter().GetResult();

    public SpoNumberCheck CheckNumbers<T>(Expression<Func<T, int?>> property, bool repair = false) where T : SPOLiteObject =>
        CheckNumbersCoreAsync(false, typeof(T), property, repair, default).GetAwaiter().GetResult();

    public Task<SpoNumberCheck> CheckNumbersAsync<T>(Expression<Func<T, long>> property, bool repair = false, CancellationToken cancellationToken = default) where T : SPOLiteObject =>
        CheckNumbersStartAsync(typeof(T), property, repair, cancellationToken);

    public Task<SpoNumberCheck> CheckNumbersAsync<T>(Expression<Func<T, long?>> property, bool repair = false, CancellationToken cancellationToken = default) where T : SPOLiteObject =>
        CheckNumbersStartAsync(typeof(T), property, repair, cancellationToken);

    public Task<SpoNumberCheck> CheckNumbersAsync<T>(Expression<Func<T, int>> property, bool repair = false, CancellationToken cancellationToken = default) where T : SPOLiteObject =>
        CheckNumbersStartAsync(typeof(T), property, repair, cancellationToken);

    public Task<SpoNumberCheck> CheckNumbersAsync<T>(Expression<Func<T, int?>> property, bool repair = false, CancellationToken cancellationToken = default) where T : SPOLiteObject =>
        CheckNumbersStartAsync(typeof(T), property, repair, cancellationToken);
#pragma warning restore RS0026

    private Task<SpoNumberCheck> CheckNumbersStartAsync(Type type, LambdaExpression property, bool repair, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return CheckNumbersCoreAsync(true, type, property, repair, cancellationToken);
    }

    private async Task<SpoNumberCheck> CheckNumbersCoreAsync(bool async, Type type, LambdaExpression property, bool repair, CancellationToken ct)
    {
        RefuseRemote("CheckNumbers");
        RefuseNested("CheckNumbers");
        ArgumentNullException.ThrowIfNull(property);
        var nested = Enter(repair ? CallKind.Change : CallKind.Read, "CheckNumbers");
        try
        {
            // Counters are per tenant and a report names no tenant, so across tenants there is nothing true to report or repair (D-88).
            RefuseAllTenants();
            ct = await BeginReadCallAsync(nested, ct, async, "CheckNumbersAsync").ConfigureAwait(false);
            await EnsureOpenAsync(async, ct);
            var info = InfoFor(type);
            var name = property.Body is MemberExpression { Member: System.Reflection.PropertyInfo member, Expression: var owner } && owner == property.Parameters[0]
                ? member.Name
                : null;
            var sequential = name is null ? null : info.Sequentials.FirstOrDefault(s => s.Property.ClrName == name);
            if (sequential is null)
                throw new ArgumentException(CoreMessages.ObjectSpaceNotSequential(info.Metadata.ClrName, name ?? property.Body.ToString()), nameof(property));
            CheckNumberAdministration(info);

            var counters = await ReadCountersAsync(async, info, sequential, ct);
            var stored = await ReadHighestNumbersAsync(async, info, sequential, ct);

            var entries = new List<SpoNumberCheckEntry>();
            List<(int Entry, SpoNumberRequest Request)>? repairs = null;
            foreach (var (values, highest) in stored)
            {
                var key = SeriesKey.Build(values, info.Table.Name, info.Table.Columns[sequential.Column].Name, SeriesKey.MaxLengthFor(model.TenantMode, model.CompanyMode));
                if (!counters.TryGetValue(key, out var next))
                {
                    entries.Add(new SpoNumberCheckEntry(values, highest, null, SpoNumberCheckState.StartsOnFirstUse));
                    continue;
                }
                if (next > highest)
                    continue;
                if (repair)
                    (repairs ??= []).Add((entries.Count, NumberRequest(info, sequential, values, count: 0) with { Floor = checked(highest + 1) }));
                entries.Add(new SpoNumberCheckEntry(values, highest, next, SpoNumberCheckState.Behind));
            }

            if (repairs is not null)
            {
                // Raised to at least "highest + 1" and never lowered: a saver that moved the counter on meanwhile keeps its place.
                await RunNumberRequestsAsync(async, info, [.. repairs.Select(r => r.Request)], ct);
                foreach (var (entry, _) in repairs)
                    entries[entry] = new SpoNumberCheckEntry(entries[entry].SeriesValues, entries[entry].HighestNumber, entries[entry].NextNumber, SpoNumberCheckState.Repaired);
            }
            return new SpoNumberCheck(entries, stored.Count);
        }
        catch (SpoObjectSpaceException denied) when (denied.NumberAdministrationEntity is not null)
        {
            await RecordNumberDenialAsync(async, denied).ConfigureAwait(false);
            throw;
        }
        catch (Exception failure) when (LockError(failure) is { } locked)
        {
            throw locked; // D-86: the provider's lock error as the typed one
        }
        finally
        {
            Leave(nested);
        }
    }

    // The counters of one sequential property: next number by series key.
    private async ValueTask<Dictionary<string, long>> ReadCountersAsync(bool async, EntityInfo info, SequentialColumn sequential, CancellationToken ct)
    {
        var table = model.SequenceCounters!; // safe: a model with a sequential property has the counter table
        var query = new SpoQuery(table,
            new SpoAndPredicate(
                new SpoComparisonPredicate(SequenceTable.EntityId, SpoComparisonOperator.Equal, model.CounterEntityOf(info, sequential.Property.Number)),
                new SpoComparisonPredicate(SequenceTable.FieldNumber, SpoComparisonOperator.Equal, sequential.Property.Number)),
            [new SpoOrdering(SequenceTable.Key, false)], null, null, [SequenceTable.Key, SequenceTable.NextValue]);
        Checkpoint(ct); // a statement boundary (D-81)
        TraceAs(SpoTraceOperation.Query, info);
        var scoped = rowScope.Series(query, SeriesCompany(info));
        var rows = async ? await connection.QueryAsync(scoped, ct) : connection.Query(scoped);
        var counters = new Dictionary<string, long>(rows.Count, StringComparer.Ordinal);
        foreach (var row in rows)
            counters[(string)row[0]!] = Convert.ToInt64(row[1], CultureInfo.InvariantCulture);
        return counters;
    }

    // The highest stored number of every series of the property, soft-deleted rows included (the unique index covers them too):
    // the values of the series fields as the properties hold them, and the number.
    private async ValueTask<List<(object[] Values, long Highest)>> ReadHighestNumbersAsync(bool async, EntityInfo info, SequentialColumn sequential, CancellationToken ct)
    {
        var number = info.Table.Columns[sequential.Column].Name;
        // The condition of the unique index, so the index serves the query.
        // The constant has the column's own type: an int number is compared with an int.
        var zero = info.Table.Columns[sequential.Column].StorageType == SpoStorageType.Int64 ? 0L : (object)0; // cast: a bare ternary would widen to long
        SpoPredicate set = new SpoAndPredicate(new SpoNullCheckPredicate(number, false), new SpoComparisonPredicate(number, SpoComparisonOperator.NotEqual, zero));
        var result = new List<(object[], long)>();
        Checkpoint(ct); // a statement boundary (D-81)
        TraceAs(SpoTraceOperation.Query, info);
        if (sequential.SeriesColumns.Count == 0)
        {
            var all = new SpoQuery(info.Table, set, [], null, null);
            var scopedAll = rowScope.Series(all, SeriesCompany(info));
            var highest = async ? await connection.AggregateAsync(scopedAll, SpoAggregate.Max, number, ct) : connection.Aggregate(scopedAll, SpoAggregate.Max, number);
            if (highest is not null and not DBNull)
                result.Add(([], Convert.ToInt64(highest, CultureInfo.InvariantCulture)));
            return result;
        }

        var keys = sequential.SeriesColumns.Select(column => info.Table.Columns[column].Name).ToArray();
        var query = new SpoQuery(info.Table, set, [.. keys.Select(key => new SpoOrdering(key, false))], null, null)
        {
            Grouping = new SpoGrouping(keys, [.. keys.Select(key => new SpoGroupOutput(SpoGroupFunction.Key, key)), new SpoGroupOutput(SpoGroupFunction.Max, number)]),
        };
        var scopedQuery = rowScope.Series(query, SeriesCompany(info));
        var rows = async ? await connection.QueryAsync(scopedQuery, ct) : connection.Query(scopedQuery);
        foreach (var row in rows)
        {
            var values = new object[keys.Length];
            for (var i = 0; i < values.Length; i++)
                values[i] = SeriesValue(info, sequential.SeriesColumns[i], row[i]!); // safe: a series field is not nullable
            result.Add((values, Convert.ToInt64(row[keys.Length], CultureInfo.InvariantCulture)));
        }
        return result;
    }

    // A series value as its property holds it, from the value a row gives: an enum comes back as its number, or as its stored
    // name when the model stores enums as text.
    private static object SeriesValue(EntityInfo info, int column, object stored)
    {
        var property = info.PropertyAt(column);
        if (property.EnumUnderlyingType is null)
            return stored;
        if (stored is string text)
        {
            foreach (var member in info.Table.Columns[column].EnumMembers ?? [])
                if (string.Equals(member.Name, text, StringComparison.Ordinal))
                    return Enum.ToObject(property.ClrType, member.Value);
            throw new InvalidOperationException(CoreMessages.ObjectSpaceSeriesValuesMismatch(info.Metadata.ClrName, property.ClrName));
        }
        return Enum.ToObject(property.ClrType, Convert.ToInt64(stored, CultureInfo.InvariantCulture));
    }
}
