using System.Collections.Concurrent;
using System.ComponentModel;
using System.Linq.Expressions;
using System.Reflection;
using System.Runtime.CompilerServices;

namespace Frelis.SPO.Abstractions.Metadata;

/// <summary>Registers result factories emitted by the FrankenSPO source generator.</summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public static class SpoGeneratedProjections
{
    private static readonly ConditionalWeakTable<Type, ConcurrentDictionary<Shape, Func<object?[], object?>>> Factories = new();

    /// <summary>Registers the first factory for the exact constructor and ordered member assignments.</summary>
    /// <typeparam name="T">The type constructed by the projection.</typeparam>
    /// <param name="shape">An expression describing the construction and assignments in argument order.</param>
    /// <param name="factory">The generated code that constructs the result from column values in that same order.</param>
    /// <remarks>Called by generated code. The shape expression supplies metadata and is never compiled or executed.</remarks>
    public static void Register<T>(Expression<Func<object?[], T>> shape, Func<object?[], T> factory)
    {
        ArgumentNullException.ThrowIfNull(shape);
        ArgumentNullException.ThrowIfNull(factory);
        if (shape.Body.Type == typeof(T) && Shape.TryRead(shape.Body, out var key))
            Factories.GetOrCreateValue(typeof(T)).TryAdd(key, values => factory(values));
    }

    internal static Func<object?[], object?>? Find(Expression body) =>
        Factories.TryGetValue(body.Type, out var factories) && Shape.TryRead(body, out var shape)
            && factories.TryGetValue(shape, out var factory) ? factory : null;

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
