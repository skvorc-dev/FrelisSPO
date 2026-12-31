using System.Diagnostics.CodeAnalysis;
using System.Linq.Expressions;
using System.Reflection;
using System.Runtime.Versioning;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Core.Query;

namespace Frelis.SPO.Core.ObjectSpace;

internal sealed partial class SpoObjectSpace
{
    [UnsupportedOSPlatform("browser")]
    [RequiresDynamicCode("Runtime evaluation constructs a closed generic query and aggregate.")]
    [RequiresUnreferencedCode("Runtime evaluation reads the mapped CLR property for the aggregate selector.")]
    public object? Evaluate(Type entityType, SpoAggregate aggregate, string? field, SpoFilter filter) =>
        EvaluateCoreAsync(false, entityType, aggregate, field, filter, default).GetAwaiter().GetResult();

    [RequiresDynamicCode("Runtime evaluation constructs a closed generic query and aggregate.")]
    [RequiresUnreferencedCode("Runtime evaluation reads the mapped CLR property for the aggregate selector.")]
    public Task<object?> EvaluateAsync(Type entityType, SpoAggregate aggregate, string? field, SpoFilter filter, CancellationToken cancellationToken = default) =>
        EvaluateCoreAsync(true, entityType, aggregate, field, filter, cancellationToken);

    [RequiresDynamicCode("Runtime evaluation constructs a closed generic query and aggregate.")]
    [RequiresUnreferencedCode("Runtime evaluation reads the mapped CLR property for the aggregate selector.")]
    private Task<object?> EvaluateCoreAsync(bool async, Type entityType, SpoAggregate aggregate, string? field, SpoFilter filter, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(filter);
        ct.ThrowIfCancellationRequested();
        var access = Access(entityType, queryable: true);
        var source = access.FilteredQuery(this, filter);
        var name = aggregate switch
        {
            SpoAggregate.Count => nameof(Queryable.Count),
            SpoAggregate.Exists => nameof(Queryable.Any),
            SpoAggregate.Sum => nameof(Queryable.Sum),
            SpoAggregate.Min => nameof(Queryable.Min),
            SpoAggregate.Max => nameof(Queryable.Max),
            SpoAggregate.Average => nameof(Queryable.Average),
            _ => throw SpoEvaluationExtensions.Unsupported(),
        };
        if (aggregate is SpoAggregate.Count or SpoAggregate.Exists)
        {
            if (field is not null)
                throw SpoEvaluationExtensions.Unsupported();
            return ExecuteScalarAsync<object?>(async, entityType, Expression.Call(typeof(Queryable), name, [entityType], source.Expression), ct);
        }

        // Access already validated the registered type. Field names resolve only against its activated model.
        var info = model.FindEntity(entityType)!;
        var column = field is null ? -1 : info.FindColumn(field);
        if (column < 0)
            throw SpoEvaluationExtensions.Unsupported();
        var mapped = info.PropertyAt(column);
        if (!string.Equals(field, mapped.ClrName, StringComparison.Ordinal) || mapped.ReferencedType is not null)
            throw SpoEvaluationExtensions.Unsupported();
        if (mapped.IsProtected)
            throw SpoQueryNotSupportedException.ForProtected(mapped.ClrName);

        var property = PublicEvaluateProperty(entityType, mapped.ClrName);
        if (property is null || property.GetMethod is not { IsPublic: true } || property.GetIndexParameters().Length != 0)
            throw SpoEvaluationExtensions.Unsupported();
        var operandType = Nullable.GetUnderlyingType(property.PropertyType) ?? property.PropertyType;
        if (operandType != mapped.ClrType || ((aggregate is SpoAggregate.Sum or SpoAggregate.Average)
            && operandType != typeof(int) && operandType != typeof(long) && operandType != typeof(double) && operandType != typeof(decimal)))
            throw SpoEvaluationExtensions.Unsupported();

        var row = Expression.Parameter(entityType);
        var selector = Expression.Lambda(Expression.Property(row, property), row);
        Type[] typeArguments = aggregate is SpoAggregate.Min or SpoAggregate.Max ? [entityType, property.PropertyType] : [entityType];
        var terminal = Expression.Call(typeof(Queryable), name, typeArguments, source.Expression, Expression.Quote(selector));
        return ExecuteScalarAsync<object?>(async, entityType, terminal, ct);
    }

    [RequiresUnreferencedCode("Runtime evaluation reads the mapped CLR property for the aggregate selector.")]
    private static PropertyInfo? PublicEvaluateProperty(Type entityType, string property)
    {
        try
        {
            return entityType.GetProperty(property, BindingFlags.Instance | BindingFlags.Public);
        }
        catch (AmbiguousMatchException)
        {
            throw SpoEvaluationExtensions.Unsupported();
        }
    }
}
