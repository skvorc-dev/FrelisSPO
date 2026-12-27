using System.Globalization;
using System.Text.Json;
using Frelis.SPO.Abstractions.Audit;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Providers;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Audit;
using Frelis.SPO.Core.Data;
using Frelis.SPO.Core.Resources;
using Frelis.SPO.Core.Sql;

namespace Frelis.SPO.Core.ObjectSpace;

internal sealed partial class SpoObjectSpace
{
    private bool AuditsNumberAdministration(EntityInfo info) =>
        model.AuditTable is not null && model.ResolveAuditLevel(info.Metadata) >= SpoAuditLevel.Changes;

    private async ValueTask<long> ChangeAuditedNumberAsync(bool async, EntityInfo info, ISpoTransaction transaction,
        SpoNumberRequest request, string operation, CancellationToken ct)
    {
        var sequential = info.Sequentials.Single(item => item.Property.Number == request.FieldNumber);
        var field = sequential.Property.ClrName;
        long? previous = null;
        long number;
        if (connection is IRowLockConnection locks)
        {
            var (prior, created) = await LockNumberCounterAsync(async, info, field, locks, transaction, request, ct);
            previous = prior;
            // Setting the first unused number of an empty counter is a legal start. The seed already set it there.
            number = request.Exact && created && prior == request.Floor
                ? prior
                : await RunNumberRequestAsync(async, info, transaction, request, ct);
        }
        else
        {
            // The public counter operation holds the series lock in this transaction. A positive floor of 1 with count
            // zero returns the previous next value without taking a number. For an exact set it would create a counter
            // too early, so use the provider's exact request directly. Its result does not report the old value.
            if (!request.Exact)
                previous = await RunNumberRequestAsync(async, info, transaction, request with { Count = 0, Floor = 1 }, ct);
            number = await RunNumberRequestAsync(async, info, transaction, request, ct);
        }
        if (request.Exact && number == 0)
            throw new SpoObjectSpaceException(SpoObjectSpaceException.SequentialSeriesPast,
                CoreMessages.ObjectSpaceSequentialSeriesPast(info.Metadata.ClrName, field));

        if (!request.Exact && request.Floor <= previous)
            return number;

        var next = checked(number + request.Count);
        var reason = AuditReason ?? SystemReason;
        var series = new string[sequential.SeriesColumns.Count];
        for (var index = 0; index < series.Length; index++)
        {
            var property = info.PropertyAt(sequential.SeriesColumns[index]);
            var value = AuditResolution.ResolveTreatment(property) == SpoAuditTreatment.Plain
                ? AuditValueFormatter.FormatPlain(request.Series[index].Value, property)
                : "[withheld]";
            series[index] = $"{property.ClrName}=\"{JsonEncodedText.Encode(value ?? string.Empty)}\"";
        }
        var previousText = previous?.ToString(CultureInfo.InvariantCulture) ?? "unknown";
        var text = FormattableString.Invariant($"operation={operation} field={field} old_next={previousText} new_next={next} series={string.Join(", ", series)} reason={reason}");
        await AuditWriter.WriteAdminEntryAsync(async, model, connection, transaction, context, SystemReason,
            SpoAuditKind.NumberAdministration, info.Metadata.Id.Value, info.Metadata.ClrName, null, text, ct,
            companyIndependent: request.Company is null || request.Company == RowScope.NoCompany,
            subjectCompany: request.Company).ConfigureAwait(false);
        return number;
    }

    private async ValueTask<(long Previous, bool Created)> LockNumberCounterAsync(bool async, EntityInfo info, string field,
        IRowLockConnection locks, ISpoTransaction transaction, SpoNumberRequest request, CancellationToken ct)
    {
        var keyValues = new List<object>(request.Counters.PrimaryKey.Count);
        if (request.Tenant is { } tenant)
            keyValues.Add(tenant);
        if (request.Company is { } company)
            keyValues.Add(company);
        keyValues.Add(request.EntityId);
        keyValues.Add(request.FieldNumber);
        keyValues.Add(request.SeriesKey);
        var key = new SpoKeyValue([.. keyValues]);
        var wait = new SpoLockWait(block?.LockWait ?? model.LockWait);
        var table = request.Counters;

        while (true)
        {
            Checkpoint(ct);
            var row = async
                ? await locks.ReadRowLockedAsync(table, key, SpoLockMode.Exclusive, wait, ct)
                : locks.ReadRowLocked(table, key, SpoLockMode.Exclusive, wait);
            if (row is not null)
                return (Convert.ToInt64(row[^1], CultureInfo.InvariantCulture), false);

            // A missing row has no row lock. Insert its seed under a savepoint. If a normal allocator
            // creates it first, lock and read the row it committed before reporting the previous number.
            var seed = await ReadNumberSeedAsync(async, info, field, request, ct);
            if (await TrySeedNumberCounterAsync(async, transaction, table, [.. keyValues, seed], ct))
                return (seed, true);
        }
    }

    private async ValueTask<long> ReadNumberSeedAsync(bool async, EntityInfo info, string field, SpoNumberRequest request, CancellationToken ct)
    {
        var number = request.Table.Columns.Single(column => column.Name == request.NumberColumn);
        var zero = number.StorageType == SpoStorageType.Int64 ? 0L : (object)0;
        SpoPredicate predicate = new SpoAndPredicate(new SpoNullCheckPredicate(number.Name, false),
            new SpoComparisonPredicate(number.Name, SpoComparisonOperator.NotEqual, zero));
        foreach (var column in request.Series)
        {
            SpoPredicate condition = column.Value is { } value
                ? new SpoComparisonPredicate(column.Column, SpoComparisonOperator.Equal, value)
                : new SpoNullCheckPredicate(column.Column, true);
            predicate = new SpoAndPredicate(predicate, condition);
        }
        var query = rowScope.Series(new SpoQuery(request.Table, predicate, [], null, null), request.Company);
        Checkpoint(ct);
        var last = async
            ? await connection.AggregateAsync(query, SpoAggregate.Max, number.Name, ct)
            : connection.Aggregate(query, SpoAggregate.Max, number.Name);
        if (last is null or DBNull)
            return 1;
        var highest = Convert.ToInt64(last, CultureInfo.InvariantCulture);
        if (highest == long.MaxValue && request.Exact)
            throw new SpoObjectSpaceException(SpoObjectSpaceException.SequentialSeriesPast,
                CoreMessages.ObjectSpaceSequentialSeriesPast(info.Metadata.ClrName, field));
        return checked(highest + 1);
    }

    private async ValueTask<bool> TrySeedNumberCounterAsync(bool async, ISpoTransaction transaction, SchemaTable table,
        IReadOnlyList<object?> values, CancellationToken ct)
    {
        var savepoint = await OpenRunSavepointAsync(async, transaction, ct);
        try
        {
            if (async) await connection.InsertAsync(transaction, table, values, ct);
            else connection.Insert(transaction, table, values);
        }
        catch (Exception failure) when (failure is SpoUniqueViolationException
            || (connection as ISqlDialectProvider)?.Dialect.MapConstraintViolation(failure, table.Name) is SpoUniqueViolationException)
        {
            await RollbackRunAsync(async, transaction, savepoint);
            return false;
        }
        await ReleaseRunAsync(async, transaction, savepoint);
        return true;
    }
}
