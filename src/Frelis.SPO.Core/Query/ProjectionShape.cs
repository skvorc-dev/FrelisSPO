using System.Collections.Concurrent;
using System.Linq.Expressions;
using System.Reflection;

namespace Frelis.SPO.Core.Query;

/// <summary>The shape of a <c>Select</c>: its constructor or initializer and the entity members it reads, never a captured value (S-35).</summary>
/// <remarks>Two selectors with the same shape compile to the same delegate, so the compiled projection is cached under this key.</remarks>
internal sealed class ProjectionShape : IEquatable<ProjectionShape>
{
    private readonly object?[] parts;
    private readonly int hash;

    private ProjectionShape(object?[] parts, bool cacheable)
    {
        this.parts = parts;
        Cacheable = cacheable;
        var hasher = new HashCode();
        foreach (var part in parts)
            hasher.Add(part);
        hash = hasher.ToHashCode();
    }

    /// <summary>The shape of <paramref name="lambda"/>.</summary>
    public static ProjectionShape Of(LambdaExpression lambda)
    {
        var parts = new List<object?>();
        var cacheable = true;
        Describe(lambda.Body, lambda.Parameters[0], parts, ref cacheable);
        return new ProjectionShape(parts.ToArray(), cacheable);
    }

    internal bool Cacheable { get; }

    // A projected integer arithmetic operand can be lifted from a scalar constant or captured member.
    // The expression tree's position and statically typed node govern the binding, not the current integer value.
    internal static bool IsLiftedInteger(Expression expression)
    {
        if (expression.Type != typeof(int) && expression.Type != typeof(long))
            return false;
        while (expression is MemberExpression { Expression: { } owner })
            expression = owner;
        return expression is ConstantExpression;
    }

    // A preorder encoding: every node writes its kind and its arity, so equal encodings are equal trees.
    private static void Describe(Expression e, ParameterExpression x, List<object?> into, ref bool cacheable)
    {
        var unwrapped = e is UnaryExpression { NodeType: ExpressionType.Convert, Operand: var lifted }
            && Nullable.GetUnderlyingType(e.Type) == lifted.Type ? lifted : e;
        if (unwrapped is MethodCallExpression registered && registered.Method.DeclaringType == typeof(SpoQueryFunctions))
        {
            // Names and operands can be captured independently even when the selectors have the same shape.
            cacheable = false;
            return;
        }
        if (unwrapped is MethodCallExpression call && call.Method.DeclaringType == typeof(Enumerable)
            && (call.Method.Name == nameof(Enumerable.Count) || CollectionConditions.AggregateKind(call) is not null))
        {
            cacheable = false;
            return;
        }
        if (unwrapped is BinaryExpression binary && ScalarFunctions.ArithmeticOperator(binary.NodeType) is not null)
        {
            // Arithmetic may contain captured values. Compiling it per query prevents a cached selector from keeping an old value.
            cacheable = false;
            return;
        }
        if (ScalarFunctions.FromExpression(unwrapped) is { } function)
        {
            into.Add(function.Function);
            into.Add(e.Type);
            var input = function.Operand;
            if (input is MemberExpression { Member.Name: "Value", Expression: { } nullable } && Nullable.GetUnderlyingType(nullable.Type) is not null)
                input = nullable;
            Describe(input, x, into, ref cacheable);
            return;
        }

        switch (e)
        {
            case NewExpression n:
                into.Add(n.Constructor);
                into.Add(n.Arguments.Count);
                foreach (var argument in n.Arguments)
                    Describe(argument, x, into, ref cacheable);
                into.Add(n.Members?.Count ?? -1);
                if (n.Members is not null)
                    foreach (var member in n.Members)
                        into.Add(member);
                return;
            case MemberInitExpression init:
                into.Add(typeof(MemberInitExpression));
                Describe(init.NewExpression, x, into, ref cacheable);
                into.Add(init.Bindings.Count);
                foreach (var binding in init.Bindings)
                {
                    into.Add(binding.BindingType);
                    if (binding is MemberAssignment assignment)
                    {
                        into.Add(assignment.Member);
                        Describe(assignment.Expression, x, into, ref cacheable);
                    }
                }
                return;
            case UnaryExpression { NodeType: ExpressionType.Convert, Operand: MemberExpression { Expression: var owner } operand } when
                Nullable.GetUnderlyingType(e.Type) == operand.Type && owner == x:
                into.Add(typeof(Nullable<>));
                into.Add(operand.Member);
                return;
            // x.ShipTo.City (card P1.F2b.12): the property and the member are the shape.
            case UnaryExpression { NodeType: ExpressionType.Convert, Operand: MemberExpression { Expression: MemberExpression { Expression: var valueOwner } valueProperty } valueMember } when
                Nullable.GetUnderlyingType(e.Type) == valueMember.Type && valueOwner == x:
                into.Add(typeof(Nullable<>));
                into.Add(valueProperty.Member);
                into.Add(valueMember.Member);
                return;
            case MemberExpression { Expression: MemberExpression { Expression: var valueOwner } valueProperty } valueMember when valueOwner == x:
                into.Add(typeof(MemberExpression));
                into.Add(valueProperty.Member);
                into.Add(valueMember.Member);
                return;
            case MemberExpression { Expression: var owner } member when owner == x:
                into.Add(typeof(MemberExpression));
                into.Add(member.Member);
                return;
            // A static member such as SpoFilterContext.RowTenant (card P1.F10.10): the member itself is the shape.
            case MemberExpression { Expression: null } member:
                into.Add(typeof(Type));
                into.Add(member.Member);
                return;
            default:
                // Anything else is rejected by Projection.Parse, so it is never cached; its kind is recorded anyway.
                into.Add(e.NodeType);
                into.Add(e.Type);
                return;
        }
    }

    public bool Equals(ProjectionShape? other) =>
        other is not null && hash == other.hash && parts.AsSpan().SequenceEqual(other.parts.AsSpan());

    public override bool Equals(object? obj) => obj is ProjectionShape other && Equals(other);

    public override int GetHashCode() => hash;
}

/// <summary>The compiled projections of one entity, keyed by shape. Bounded: past <see cref="Capacity"/> shapes, new ones are compiled but not kept.</summary>
internal sealed class ProjectionCache
{
    /// <summary>The number of shapes kept per entity.</summary>
    public const int Capacity = 256;

    private readonly ConcurrentDictionary<ProjectionShape, Projection> entries = new();
    private readonly ConcurrentDictionary<ProjectionShape, Remote.RemoteProjection> remoteEntries = new();
    private readonly object gate = new();
    private int compiles;

    /// <summary>The number of projections compiled through this cache, including those not kept; a hit compiles nothing.</summary>
    internal int Compiles => Volatile.Read(ref compiles);

    /// <summary>Returns the projection for <paramref name="shape"/>, creating it with <paramref name="create"/> on the first request.</summary>
    public Projection GetOrCreate(ProjectionShape shape, Func<Projection> create)
    {
        if (entries.TryGetValue(shape, out var cached))
            return cached;
        var created = create();
        Interlocked.Increment(ref compiles);
        lock (gate)
        {
            if (entries.Count < Capacity)
                entries.TryAdd(shape, created);
        }
        return created;
    }

    /// <summary>The same for the projection a remote client builds (card P1.F26.28): its own entries, the same bound and the same compile count.</summary>
    public Remote.RemoteProjection GetOrCreateRemote(ProjectionShape shape, Func<Remote.RemoteProjection> create)
    {
        if (remoteEntries.TryGetValue(shape, out var cached))
            return cached;
        var created = create();
        Interlocked.Increment(ref compiles);
        lock (gate)
        {
            if (remoteEntries.Count < Capacity)
                remoteEntries.TryAdd(shape, created);
        }
        return created;
    }
}
