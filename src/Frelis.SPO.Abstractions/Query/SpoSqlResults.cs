using System.Collections.Concurrent;
using System.ComponentModel;

namespace Frelis.SPO.Abstractions.Query;

/// <summary>One member of a <c>[SpoSqlResult]</c> type, as the generator describes it (card P1.F21.2). Only generated code uses it.</summary>
/// <param name="Name">The member's name, matched to a column name case-insensitively.</param>
/// <param name="ClrType">The member's type without <c>Nullable&lt;&gt;</c>.</param>
/// <param name="IsNullable">Whether the member can hold NULL.</param>
[EditorBrowsable(EditorBrowsableState.Never)]
public sealed record SpoSqlResultMember(string Name, Type ClrType, bool IsNullable);

/// <summary>The generated reader of a <c>[SpoSqlResult]</c> type: its members in order and the way to build one from their values (card P1.F21.2). Only generated code uses it.</summary>
/// <typeparam name="T">The result type.</typeparam>
[EditorBrowsable(EditorBrowsableState.Never)]
public sealed class SpoSqlResultShape<T> : SpoSqlResultShape where T : class
{
    private readonly Func<object?[], T> create;

    /// <summary>Creates the shape; called by generated code.</summary>
    /// <param name="members">The members in the order <paramref name="create"/> reads its values.</param>
    /// <param name="create">Builds one result from its member values, with no reflection.</param>
    public SpoSqlResultShape(IReadOnlyList<SpoSqlResultMember> members, Func<object?[], T> create) : base(typeof(T), members)
    {
        ArgumentNullException.ThrowIfNull(create);
        this.create = create;
    }

    internal override object Create(object?[] values) => create(values);
}

/// <summary>The non-generic base of <see cref="SpoSqlResultShape{T}"/>.</summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public abstract class SpoSqlResultShape
{
    private protected SpoSqlResultShape(Type type, IReadOnlyList<SpoSqlResultMember> members)
    {
        Type = type;
        Members = members;
    }

    internal Type Type { get; }

    internal IReadOnlyList<SpoSqlResultMember> Members { get; }

    internal abstract object Create(object?[] values);
}

/// <summary>The registry of the generated readers; each <c>[SpoSqlResult]</c> type registers itself from a module initializer (card P1.F21.2).</summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public static class SpoSqlResults
{
    private static readonly ConcurrentDictionary<Type, SpoSqlResultShape> Shapes = new();

    /// <summary>Registers the reader of a result type; called by generated code.</summary>
    /// <typeparam name="T">The result type.</typeparam>
    /// <param name="shape">The reader.</param>
    public static void Register<T>(SpoSqlResultShape<T> shape) where T : class
    {
        ArgumentNullException.ThrowIfNull(shape);
        Shapes[typeof(T)] = shape;
    }

    internal static SpoSqlResultShape? Find(Type type) => Shapes.TryGetValue(type, out var shape) ? shape : null;
}
