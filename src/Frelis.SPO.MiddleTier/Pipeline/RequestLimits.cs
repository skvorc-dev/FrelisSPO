using System.Text.Json;
using Frelis.SPO.Core.Remote;
using Frelis.SPO.MiddleTier.Operations;

namespace Frelis.SPO.MiddleTier.Pipeline;

/// <summary>
/// The structural limits of a parsed request, checked after the caller is vetted and before the allowlist and any database work (D-164, card P1.F26.7). A request
/// at a limit passes; one past it is refused with the limit's name.
/// </summary>
/// <remarks>
/// The filter is measured as JSON: its depth is the nesting of objects and arrays, its nodes are its objects, and every array in it is held
/// to <see cref="SpoMiddleTierOptions.MaxInItems"/>. Card P1.F26.8 checks each node against the model.
/// </remarks>
internal static class RequestLimits
{
    public static void Check(object body, SpoMiddleTierOptions options)
    {
        switch (body)
        {
            case SpoRemoteQueryRead read: Query(read.Query, options); break;
            case SpoRemoteScalar scalar: Query(scalar.Query, options); break;
            case SpoRemoteLoad load: Items(load.OwnerKeys.Count, options); break;
            // A refresh answers a row per key, so the keys are held to the smaller of the list bound and the answer's row budget (card P1.F26.27).
            case SpoRemoteRefresh refresh: Items(refresh.Keys.Count, options); Rows(refresh.Keys.Count, options); break;
            case SpoChangeSet set:
                Changes(set, options);
                break;
        }
    }

    private static void Changes(SpoChangeSet set, SpoMiddleTierOptions options)
    {
        if (set.Entries is null)
            return; // PathCheck refuses the shape
        if (set.Entries.Count > options.MaxChangeSetEntries)
            throw RemoteError.Limit(400, nameof(SpoMiddleTierOptions.MaxChangeSetEntries));
        // Every field is looked up in the model later; a bound here keeps that work in proportion to the model, not to the body.
        foreach (var entry in set.Entries)
        {
            if (entry is null)
                throw new SpoWireException(Core.Resources.WireMessages.WireMessageInvalid); // a null element is a malformed body, not a server fault
            var fields = entry switch
            {
                SpoChangeInsert insert => insert.Fields,
                SpoChangeUpdate update => update.Fields,
                SpoChangeRestore restore => restore.Fields,
                SpoChangeDelete delete => delete.Fields,
                _ => null,
            };
            if (fields?.Count > options.MaxChangeSetFields)
                throw RemoteError.Limit(400, nameof(SpoMiddleTierOptions.MaxChangeSetFields));
        }
    }

    private static void Query(SpoRemoteQuery query, SpoMiddleTierOptions options)
    {
        // One row past the page: the look-ahead row of ToPage, which tells the client whether a next page exists.
        if (query.Take is { } take && take > options.MaxPageSize + 1)
            throw RemoteError.Limit(400, nameof(SpoMiddleTierOptions.MaxPageSize));
        if (query.Take < 0 || query.Skip < 0)
            throw new SpoWireException(Core.Resources.WireMessages.WireMessageInvalid);
        // Card P1.F26.37: each include, sort key and selected path is looked up in the model, so each list has its own fixed bound here, before the
        // allowlist (the answer does not depend on whether the entity is exposed); a null element is a malformed body.
        if (query.Include is { } include)
        {
            if (include.Count > PathCheck.MaxIncludePaths)
                throw RemoteError.Limit(400, nameof(PathCheck.MaxIncludePaths));
            foreach (var path in include)
            {
                if (path is null)
                    throw new SpoWireException(Core.Resources.WireMessages.WireMessageInvalid);
                if (path.Count > options.MaxIncludeDepth)
                    throw RemoteError.Limit(400, nameof(SpoMiddleTierOptions.MaxIncludeDepth));
            }
        }
        if (query.Sort is { } sort)
        {
            if (sort.Count > PathCheck.MaxSortKeys)
                throw RemoteError.Limit(400, nameof(PathCheck.MaxSortKeys));
            if (sort.Any(static key => key is null))
                throw new SpoWireException(Core.Resources.WireMessages.WireMessageInvalid);
        }
        if (query.Select is { } select)
        {
            if (select.Count > PathCheck.MaxSelectPaths)
                throw RemoteError.Limit(400, nameof(PathCheck.MaxSelectPaths));
            if (select.Any(static path => path is null))
                throw new SpoWireException(Core.Resources.WireMessages.WireMessageInvalid);
        }
        var nodes = 0;
        foreach (var sortKey in query.Sort ?? [])
            if (sortKey.Expression is { } expression)
                Filter(expression, 1, ref nodes, options);
        if (query.SelectExpressions is { } expressions)
        {
            if (expressions.Count > PathCheck.MaxSelectPaths)
                throw RemoteError.Limit(400, nameof(PathCheck.MaxSelectPaths));
            foreach (var expression in expressions)
                if (expression is { } computed)
                    Filter(computed, 1, ref nodes, options);
        }
        if (query.Filter is { } filter)
            Filter(filter, 1, ref nodes, options);
    }

    private static void Filter(JsonElement element, int depth, ref int nodes, SpoMiddleTierOptions options)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                if (depth > options.MaxFilterDepth)
                    throw RemoteError.Limit(400, nameof(SpoMiddleTierOptions.MaxFilterDepth));
                if (++nodes > options.MaxFilterNodes)
                    throw RemoteError.Limit(400, nameof(SpoMiddleTierOptions.MaxFilterNodes));
                foreach (var property in element.EnumerateObject())
                    Filter(property.Value, depth + 1, ref nodes, options);
                break;
            case JsonValueKind.Array:
                if (depth > options.MaxFilterDepth)
                    throw RemoteError.Limit(400, nameof(SpoMiddleTierOptions.MaxFilterDepth));
                Items(element.GetArrayLength(), options);
                foreach (var item in element.EnumerateArray())
                    Filter(item, depth + 1, ref nodes, options);
                break;
        }
    }

    private static void Rows(int count, SpoMiddleTierOptions options)
    {
        if (count > options.MaxPageSize)
            throw RemoteError.Limit(400, nameof(SpoMiddleTierOptions.MaxPageSize));
    }

    private static void Items(int count, SpoMiddleTierOptions options)
    {
        if (count > options.MaxInItems)
            throw RemoteError.Limit(400, nameof(SpoMiddleTierOptions.MaxInItems));
    }
}
