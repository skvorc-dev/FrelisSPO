using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Providers;
using Frelis.SPO.Core.Diagnostics;
using Frelis.SPO.Core.Resources;

namespace Frelis.SPO.Core.ObjectSpace;

// Sequential numbers (D-87, card P1.F8.3a): the commit assigns them inside its transaction, behind the row locks of the server
// hooks and in front of the server hooks themselves.
internal sealed partial class SpoObjectSpace
{
    /// <summary>An object that gets a number in this commit, with the property, its value now and whether the application had touched it.</summary>
    private readonly record struct Numbered(Tracked Tracked, SequentialColumn Sequential, object? Before, bool WasChanged);

    /// <summary>The objects of one counter in this commit: those that get a number, and the highest number an import brought.</summary>
    private sealed class NumberGroup(Tracked first, SequentialColumn sequential, Guid? company)
    {
        /// <summary>In company mode the company of the series: the company of a company-owned class's rows, else the empty company; null without company mode.</summary>
        public Guid? Company { get; } = company;

        /// <summary>An object of the series: its values are the series values.</summary>
        public Tracked First { get; } = first;

        public SequentialColumn Sequential { get; } = sequential;

        public List<Numbered> Objects { get; } = [];

        public long HighestSupplied { get; set; }
    }

    /// <summary>
    /// A number this commit assigned: what it takes to put the object back when the commit, or the block around it, fails
    /// (<see cref="RestoreNumbers"/>), and what the rules compare with behind the server hooks.
    /// </summary>
    private readonly record struct AssignedNumber(Tracked Tracked, SequentialColumn Sequential, object? Before, bool WasChanged, long Number, string Key);

    /// <summary>
    /// Assigns the sequential numbers of this commit. An object takes part when it is inserted or updated by the commit, its
    /// number is not set (0 or null) and its <c>AssignWhen</c> is true now, or it has none; a number once set is never taken
    /// away. Objects are grouped by counter: entity, property and series. The counters are taken in the ordinal order of that
    /// triple (behind the company, in company mode: each company has its own counters, D-157), so two commits never wait for each other on counters alone; inside a group the numbers follow the commit's
    /// order of objects. Each group is one statement, and the counter row stays locked until the transaction ends.
    /// </summary>
    /// <param name="assigned">Takes every number as it is set, so a failure in the middle still puts all of them back.</param>
    private async ValueTask AssignNumbersAsync(bool async, ISpoTransaction transaction, List<AssignedNumber> assigned, CancellationToken ct)
    {
        Dictionary<(Guid Entity, int Field, Guid Company, string Key), NumberGroup>? groups = null;
        // New objects in the order they were added, then the changed ones.
        for (var i = 0; i < added.Count; i++)
            if (!added[i].SkipsDatabase)
                groups = await CollectAsync(async, added[i], groups, ct);
        foreach (var tracked in PendingSnapshot())
            if (!tracked.IsNew && !tracked.SkipsDatabase && !tracked.Forgotten && !tracked.PendingDelete && tracked.Entity.SpoHasChanges)
                groups = await CollectAsync(async, tracked, groups, ct);
        if (groups is null)
            return;

        var counters = model.SequenceCounters!; // safe: the caller checked it
        var keys = groups.Keys.ToList();
        keys.Sort(static (left, right) =>
        {
            var byEntity = left.Entity.CompareTo(right.Entity);
            if (byEntity != 0)
                return byEntity;
            var byField = left.Field.CompareTo(right.Field);
            if (byField != 0)
                return byField;
            var byCompany = left.Company.CompareTo(right.Company);
            return byCompany != 0 ? byCompany : string.CompareOrdinal(left.Key, right.Key);
        });
        foreach (var key in keys)
        {
            var group = groups[key];
            var (first, info) = (group.First, group.First.Info);
            // Card P1.F2b.8b: a class of a hierarchy counts in the table that stores its number, not in its root's.
            var (numberTable, numberColumn, seriesColumns) = info.NumberColumns(group.Sequential);
            var series = new SpoColumnValue[seriesColumns.Length];
            for (var s = 0; s < series.Length; s++)
                series[s] = new SpoColumnValue(seriesColumns[s], info.ValueOf(first.Entity, group.Sequential.SeriesColumns[s]));
            // Supplied numbers of the group (an import): the counter is first raised past the highest of them, in the same statement.
            var request = rowScope.Numbers(new SpoNumberRequest(counters, numberTable, numberColumn, series, key.Entity, key.Field, key.Key,
                group.Objects.Count)
            {
                Floor = group.HighestSupplied > 0 ? checked(group.HighestSupplied + 1) : 0,
            }, group.Company);

            var number = group.HighestSupplied > 0 && AuditsNumberAdministration(info)
                ? await ChangeAuditedNumberAsync(async, info, transaction, request, "import", ct)
                : await RunNumberRequestAsync(async, info, transaction, request, ct);
            foreach (var numbered in group.Objects)
            {
                // Through the property's own setter: the change is tracked, so the update of a loaded object carries the column.
                var property = numbered.Sequential.Property;
                assigned.Add(new AssignedNumber(numbered.Tracked, numbered.Sequential, numbered.Before, numbered.WasChanged, number, key.Key));
                // Boxed as the property's own type: an int property takes a boxed int, not a boxed long.
                property.SetValue!(numbered.Tracked.Entity, property.ClrType == typeof(int) ? (object)checked((int)number) : number);
                number++;
            }
        }
    }

    private async ValueTask<Dictionary<(Guid Entity, int Field, Guid Company, string Key), NumberGroup>?> CollectAsync(bool async, Tracked tracked,
        Dictionary<(Guid Entity, int Field, Guid Company, string Key), NumberGroup>? groups, CancellationToken ct)
    {
        var info = tracked.Info;
        for (var i = 0; i < info.Sequentials.Count; i++)
        {
            var sequential = info.Sequentials[i];
            var current = info.ValueOf(tracked.Entity, sequential.Column);
            var supplied = NumberOf(current);
            // Assigned: it stays. A number a new object brings (only inside AcceptSuppliedNumbers, the rules saw to that) moves its counter.
            if (supplied != 0 && !tracked.IsNew)
                continue;
            // A supplied number is an import (card P1.F10.11): the same check as the other administrative number calls.
            if (supplied != 0 && !MayAdministerNumbers(info))
                throw NumberAdministrationDenied(info, ofRow: true, await CompanyOfRefusedRowAsync(async, tracked, ct));
            if (supplied == 0 && sequential.Property.Sequential!.AssignWhen is { } assignWhen && !assignWhen(tracked.Entity))
                continue;
            var key = SeriesKeyOf(tracked, sequential);
            groups ??= [];
            // In company mode the series is the company's: the row's own (the current company's or its owner's), the empty company for a class
            // that is not company-owned. The same company the row is stamped with.
            Guid? company = null;
            if (model.CompanyMode)
                company = info.Table.CompanyColumn is null ? RowScope.NoCompany : await StampedCompanyAsync(async, info, tracked.Entity, ct);
            // Card P1.F2b.10: the counter of the declaring class, shared by the classes below it.
            var id = (model.CounterEntityOf(info, sequential.Property.Number), sequential.Property.Number, company ?? Guid.Empty, key);
            if (!groups.TryGetValue(id, out var group))
                groups[id] = group = new NumberGroup(tracked, sequential, company);
            if (supplied != 0)
                group.HighestSupplied = Math.Max(group.HighestSupplied, supplied);
            else
                group.Objects.Add(new Numbered(tracked, sequential, current, info.IsChanged(tracked.Entity, sequential.Column)));
        }
        return groups;
    }

    /// <summary>
    /// Puts the numbers of a commit that failed, or of a block that is rolled back, off their objects again (D-87, D-30): the
    /// counter went back with the transaction, so the next save takes the same numbers. The value returns through the system
    /// path, and the change bit to what it was before the commit set the number.
    /// </summary>
    private static void RestoreNumbers(List<AssignedNumber> assigned)
    {
        for (var i = assigned.Count - 1; i >= 0; i--)
        {
            var (tracked, sequential, before, wasChanged, _, _) = assigned[i];
            var entity = tracked.Entity;
            entity.SpoBeginLoading(); // setters only store
            try
            {
                sequential.Property.SetValue!(entity, before); // safe: a sequential property is a stored one, with a setter
            }
            finally
            {
                entity.SpoAbortLoading();
            }
            if (tracked.Info.Slots(entity)[sequential.Column] is >= 0 and var slot)
            {
                entity.SpoNoteWrite(slot); // written back past the setter
                if (!wasChanged)
                    entity.SpoForgetChange(slot);
            }
            entity.SpoRaisePropertyChanged(sequential.Property.ClrName);
        }
    }

    /// <summary>
    /// The rules of a numbered property (D-87), before anything is written: only a save assigns the number, an assigned number
    /// never changes, and its series fields are frozen with it. A value set back to what it was is not a change.
    /// </summary>
    /// <param name="assigned">
    /// The numbers this commit assigned, when the check runs behind the server hooks: such an object must still hold the number
    /// and the series values it was numbered with. Null in front of the transaction.
    /// </param>
    private void CheckSequentialRules(List<AssignedNumber>? assigned)
    {
        Dictionary<(SPOLiteObject, int), AssignedNumber>? byObject = null;
        if (assigned is { Count: > 0 })
        {
            byObject = new(assigned.Count);
            foreach (var number in assigned)
                byObject[(number.Tracked.Entity, number.Sequential.Column)] = number;
        }

        foreach (var tracked in PendingSnapshot())
        {
            var info = tracked.Info;
            if (info.Sequentials.Count == 0 || tracked.SkipsDatabase || tracked.Forgotten || RowGoes(tracked))
                continue;
            var entity = tracked.Entity;
            for (var i = 0; i < info.Sequentials.Count; i++)
            {
                var sequential = info.Sequentials[i];
                var current = info.ValueOf(entity, sequential.Column);
                if (byObject is not null && byObject.TryGetValue((entity, sequential.Column), out var mine))
                {
                    if (NumberOf(current) != mine.Number)
                        throw NumberChanged(tracked, sequential);
                    // The series values are those the number was taken for; the first series field is named when they are not.
                    if (sequential.SeriesColumns.Count > 0 && !string.Equals(SeriesKeyOf(tracked, sequential), mine.Key, StringComparison.Ordinal))
                        throw SeriesChanged(tracked, sequential, sequential.SeriesColumns[0]);
                    continue;
                }
                if (tracked.IsNew)
                {
                    // A new object's number is the save's to give, unless the application said it supplies numbers.
                    if (NumberOf(current) != 0 && suppliedNumbers == 0)
                        throw NumberChanged(tracked, sequential);
                    continue;
                }
                // Null and 0 are both "not set": moving between them changes nothing.
                if (info.DiffersFromOriginal(entity, sequential.Column) && (NumberOf(current) != 0 || NumberOf(info.OriginalValue(entity, sequential.Column)) != 0))
                    throw NumberChanged(tracked, sequential);
                if (NumberOf(current) == 0)
                    continue;
                foreach (var series in sequential.SeriesColumns)
                    if (info.DiffersFromOriginal(entity, series))
                        throw SeriesChanged(tracked, sequential, series);
            }
        }
    }

    private static long NumberOf(object? value) => value is null ? 0 : Convert.ToInt64(value, System.Globalization.CultureInfo.InvariantCulture);

    private string SeriesKeyOf(Tracked tracked, SequentialColumn sequential)
    {
        var info = tracked.Info;
        var values = new object[sequential.SeriesColumns.Count];
        for (var s = 0; s < values.Length; s++)
            values[s] = info.ValueOf(tracked.Entity, sequential.SeriesColumns[s])!; // a null is refused by the key, as an unsupported value
        try
        {
            return SeriesKey.Build(values, info.Table.Name, info.Table.Columns[sequential.Column].Name, SeriesKey.MaxLengthFor(model.TenantMode, model.CompanyMode));
        }
        catch (Exception ex) when (NoteClass(ex, info))
        {
            throw;
        }
    }

    private static SpoObjectSpaceException NumberChanged(Tracked tracked, SequentialColumn sequential) => new(
        SpoObjectSpaceException.SequentialNumberChanged,
        CoreMessages.ObjectSpaceSequentialNumberChanged(tracked.Info.Metadata.ClrName, sequential.Property.ClrName), tracked.Key);

    private static SpoObjectSpaceException SeriesChanged(Tracked tracked, SequentialColumn sequential, int seriesColumn) => new(
        SpoObjectSpaceException.SequentialSeriesChanged,
        CoreMessages.ObjectSpaceSequentialSeriesChanged(tracked.Info.Metadata.ClrName, tracked.Info.PropertyAt(seriesColumn).ClrName, sequential.Property.ClrName),
        tracked.Key);
}
