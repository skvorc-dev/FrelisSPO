using Frelis.SPO.Abstractions.Entities;

namespace Frelis.SPO.Core.ObjectSpace;

/// <summary>Puts rows in the order a save must write them: a row after the rows it refers to, or before them (D-63).</summary>
/// <remarks>
/// The order is stable: a row that has no relation to another keeps its place, and rows are only moved as far as a reference demands.
/// A row that refers to a row outside the list, or to nothing, is not constrained. Rows that refer to each other in a cycle (only possible
/// through nullable foreign keys) keep their original order after the rows that could be placed, and the database decides.
/// </remarks>
internal static class SaveOrder
{
    /// <summary>Sorts <paramref name="rows"/>.</summary>
    /// <param name="rows">The rows in their original order.</param>
    /// <param name="identity">The identity-map key of a row.</param>
    /// <param name="referencesOf">The identity-map keys of the rows a row refers to through its foreign keys.</param>
    /// <param name="targetsFirst">True to put a referred row before the rows that refer to it (insert, update); false to put it after (delete).</param>
    /// <param name="hasReferences">Optional check whether a row has any reference property; when none in the batch does, <paramref name="rows"/> is returned as-is.</param>
    public static IReadOnlyList<T> Sort<T>(
        IReadOnlyList<T> rows, Func<T, (string Entity, SpoKeyValue Key)> identity, Func<T, IEnumerable<(string Entity, SpoKeyValue Key)>> referencesOf, bool targetsFirst,
        Func<T, bool>? hasReferences = null) =>
        Sort(rows, identity, referencesOf, targetsFirst, hasReferences, out _);

    /// <summary>
    /// Sorts rows that are inserted (D-83): as <see cref="Sort{T}(IReadOnlyList{T}, Func{T, ValueTuple{string, SpoKeyValue}}, Func{T, IEnumerable{ValueTuple{string, SpoKeyValue}}}, bool, Func{T, bool}?)"/>
    /// with the referred rows first, and the rows of a cycle (with the rows that wait for them) behind all others, ordered among
    /// themselves by their required references alone. An optional reference to a row that comes later is then left empty by the
    /// insert and set afterwards.
    /// </summary>
    /// <param name="rows">The rows in their original order.</param>
    /// <param name="identity">The identity-map key of a row.</param>
    /// <param name="referencesOf">The identity-map keys of the rows a row refers to.</param>
    /// <param name="requiredReferencesOf">The same for the references that cannot be null.</param>
    /// <param name="hasReferences">Optional check whether a row has any reference property.</param>
    /// <param name="firstInCycle">The position of the first row that is part of a cycle or waits for one; the row count when there is no cycle.</param>
    /// <remarks>
    /// Among the rows whose references are placed, the next one is the first of the entity placed last, then the first of all (card P1.F6.9): the
    /// order stays inside the dependency rules, and rows of one entity that do not depend on each other end up together, so a commit can send
    /// them in one statement. A commit whose rows are all of one entity, or that has no references and one entity, keeps its order.
    /// </remarks>
    public static IReadOnlyList<T> SortInserts<T>(
        IReadOnlyList<T> rows, Func<T, (string Entity, SpoKeyValue Key)> identity, Func<T, IEnumerable<(string Entity, SpoKeyValue Key)>> referencesOf,
        Func<T, IEnumerable<(string Entity, SpoKeyValue Key)>> requiredReferencesOf, Func<T, bool>? hasReferences, out int firstInCycle)
    {
        var sorted = Sort(rows, identity, referencesOf, targetsFirst: true, hasReferences, out firstInCycle, groupByEntity: true);
        if (firstInCycle >= sorted.Count)
            return sorted;
        var tail = new List<T>(sorted.Count - firstInCycle);
        for (var i = firstInCycle; i < sorted.Count; i++)
            tail.Add(sorted[i]);
        var result = new List<T>(sorted.Count);
        for (var i = 0; i < firstInCycle; i++)
            result.Add(sorted[i]);
        result.AddRange(Sort(tail, identity, requiredReferencesOf, targetsFirst: true, hasReferences, out _));
        return result;
    }

    private static IReadOnlyList<T> Sort<T>(
        IReadOnlyList<T> rows, Func<T, (string Entity, SpoKeyValue Key)> identity, Func<T, IEnumerable<(string Entity, SpoKeyValue Key)>> referencesOf, bool targetsFirst,
        Func<T, bool>? hasReferences, out int placedCount, bool groupByEntity = false)
    {
        placedCount = rows.Count;
        if (rows.Count < 2)
            return rows;

        var grouping = false;
        if (groupByEntity)
        {
            var first = identity(rows[0]).Entity;
            for (var i = 1; i < rows.Count && !grouping; i++)
                grouping = !string.Equals(identity(rows[i]).Entity, first, StringComparison.Ordinal);
        }

        if (hasReferences is not null && !grouping)
        {
            var any = false;
            for (var i = 0; i < rows.Count; i++)
            {
                if (hasReferences(rows[i]))
                {
                    any = true;
                    break;
                }
            }
            if (!any)
                return rows;
        }

        var indexOf = new Dictionary<(string Entity, SpoKeyValue Key), int>(rows.Count);
        for (var i = 0; i < rows.Count; i++)
            indexOf[identity(rows[i])] = i;

        var waitingFor = new int[rows.Count];
        var unblocks = new List<int>?[rows.Count];
        var anyEdge = false;
        for (var i = 0; i < rows.Count; i++)
        {
            if (hasReferences is not null && !hasReferences(rows[i]))
                continue;
            foreach (var reference in referencesOf(rows[i]))
            {
                if (!indexOf.TryGetValue(reference, out var target) || target == i)
                    continue;
                var (first, second) = targetsFirst ? (target, i) : (i, target);
                (unblocks[first] ??= []).Add(second);
                waitingFor[second]++;
                anyEdge = true;
            }
        }
        if (!anyEdge && !grouping)
            return rows;

        var ready = new SortedSet<int>();
        var entities = grouping ? new string[rows.Count] : null;
        var readyOf = grouping ? new Dictionary<string, SortedSet<int>>(StringComparer.Ordinal) : null;
        if (entities is not null)
            for (var i = 0; i < rows.Count; i++)
                entities[i] = identity(rows[i]).Entity;
        void MakeReady(int row)
        {
            ready.Add(row);
            if (readyOf is null)
                return;
            if (!readyOf.TryGetValue(entities![row], out var set))
                readyOf[entities[row]] = set = [];
            set.Add(row);
        }
        for (var i = 0; i < rows.Count; i++)
            if (waitingFor[i] == 0)
                MakeReady(i);
        var result = new List<T>(rows.Count);
        var placed = new bool[rows.Count];
        string? last = null;
        while (ready.Count > 0)
        {
            var next = last is not null && readyOf![last] is { Count: > 0 } same ? same.Min : ready.Min;
            ready.Remove(next);
            if (readyOf is not null)
            {
                last = entities![next];
                readyOf[last].Remove(next);
            }
            placed[next] = true;
            result.Add(rows[next]);
            if (unblocks[next] is { } list)
                foreach (var later in list)
                    if (--waitingFor[later] == 0)
                        MakeReady(later);
        }
        placedCount = result.Count;
        for (var i = 0; i < rows.Count; i++)
            if (!placed[i])
                result.Add(rows[i]);
        return result;
    }
}
