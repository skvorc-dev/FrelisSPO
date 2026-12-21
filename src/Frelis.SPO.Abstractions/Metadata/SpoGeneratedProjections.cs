using System.Collections.Concurrent;
using System.ComponentModel;
using System.Linq.Expressions;
using System.Reflection;
using System.Runtime.CompilerServices;
using Frelis.SPO.Abstractions.Data;

namespace Frelis.SPO.Abstractions.Metadata;

/// <summary>Registers result factories emitted by the FrankenSPO source generator.</summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public static class SpoGeneratedProjections
{
    private static readonly ConditionalWeakTable<Type, ConcurrentDictionary<Shape, FactoriesForShape>> Factories = new();

    /// <summary>Registers the first factory for the exact constructor and ordered member assignments.</summary>
    /// <typeparam name="T">The type constructed by the projection.</typeparam>
    /// <param name="shape">An expression describing the construction and assignments in argument order.</param>
    /// <param name="factory">The generated code that constructs the result from column values in that same order.</param>
    /// <remarks>Called by generated code. The shape expression supplies metadata and is never compiled or executed.</remarks>
    public static void Register<T>(Expression<Func<object?[], T>> shape, Func<object?[], T> factory)
    {
        RegisterCore(shape, factory, null);
    }

    /// <summary>Registers a factory with a direct typed reader for projections of non-null scalar columns.</summary>
    /// <typeparam name="T">The type constructed by the projection.</typeparam>
    /// <param name="shape">An expression describing the construction and assignments in argument order.</param>
    /// <param name="factory">The generated factory for boxed rows.</param>
    /// <param name="read">The generated reader of the selected column ordinals in construction order.</param>
    /// <remarks>Called by generated code. The ordinals are supplied by the validated query and must not be changed by the reader.</remarks>
    public static void Register<T>(Expression<Func<object?[], T>> shape, Func<object?[], T> factory, Func<ISpoRowReader, int[], T> read)
    {
        ArgumentNullException.ThrowIfNull(read);
        RegisterCore(shape, factory, read);
    }

    private static void RegisterCore<T>(Expression<Func<object?[], T>> shape, Func<object?[], T> factory, Func<ISpoRowReader, int[], T>? read)
    {
        ArgumentNullException.ThrowIfNull(shape);
        ArgumentNullException.ThrowIfNull(factory);
        if (shape.Body.Type == typeof(T) && Shape.TryRead(shape.Body, out var key))
            Factories.GetOrCreateValue(typeof(T)).TryAdd(key, new(values => factory(values), read is null ? null : (row, slots) => read(row, slots)));
    }

    internal static Func<object?[], object?>? Find(Expression body) => FindFactories(body)?.Boxed;

    internal static Func<ISpoRowReader, int[], object?>? FindTyped(Expression body) => FindFactories(body)?.Typed;

    private static FactoriesForShape? FindFactories(Expression body) =>
        Factories.TryGetValue(body.Type, out var factories) && Shape.TryRead(body, out var shape)
            && factories.TryGetValue(shape, out var factory) ? factory : null;

    private sealed record FactoriesForShape(Func<object?[], object?> Boxed, Func<ISpoRowReader, int[], object?>? Typed);

    private readonly struct Shape(ConstructorInfo constructor, MemberInfo[] assignments) : IEquatable<Shape>
    {
        private ConstructorInfo Constructor => constructor;
        private MemberInfo[] Assignments => assignments;

        internal static bool TryRead(Expression body, out Shape shape)
        {
            switch (body)
            {
                case NewExpression { Constructor: { } constructor }:
                    shape = new(constructor, []);
                    return true;
                case MemberInitExpression { NewExpression.Constructor: { } initializer } init:
                    var members = new MemberInfo[init.Bindings.Count];
                    for (var index = 0; index < members.Length; index++)
                    {
                        if (init.Bindings[index] is not MemberAssignment assignment)
                        {
                            shape = default;
                            return false;
                        }
                        members[index] = assignment.Member;
                    }
                    shape = new(initializer, members);
                    return true;
                default:
                    shape = default;
                    return false;
            }
        }

        public bool Equals(Shape other) =>
            Constructor.Equals(other.Constructor) && Assignments.AsSpan().SequenceEqual(other.Assignments);

        public override bool Equals(object? obj) => obj is Shape other && Equals(other);

        public override int GetHashCode()
        {
            var hash = new HashCode();
            hash.Add(Constructor);
            foreach (var member in Assignments)
                hash.Add(member);
            return hash.ToHashCode();
        }
    }
}
