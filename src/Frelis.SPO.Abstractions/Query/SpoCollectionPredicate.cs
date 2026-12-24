using Frelis.SPO.Abstractions.Schema;

namespace Frelis.SPO.Abstractions.Query;

/// <summary>What a <see cref="SpoCollectionPredicate"/> asks of the children of an owner row (card P1.F18.11).</summary>
internal enum SpoCollectionKind
{
    /// <summary>At least one visible child satisfies the condition (or exists, without one).</summary>
    Any,

    /// <summary>No visible child violates the condition; an owner without visible children satisfies it.</summary>
    All,

    /// <summary>The number of visible children that satisfy the condition, compared with a constant.</summary>
    Count,
    Sum,
    Min,
    Max,
    Registered,
}

/// <summary>
/// A condition over the children of the row: <c>EXISTS</c>, <c>NOT EXISTS (… AND NOT condition)</c> or a correlated count (card P1.F18.11, D-165).
/// </summary>
/// <remarks>
/// Internal. The translator and the filter renderer create it unscoped; only Core's row scope fills <see cref="Where"/> (the child's tenant,
/// company, soft delete and read filters) and sets <see cref="Scoped"/>, and the renderer refuses a node that did not pass there, so no
/// child the context may not see can make an owner match or change a count. The quantifier's negation wraps <see cref="Condition"/> only,
/// never the scope.
/// </remarks>
/// <param name="Kind">The quantifier.</param>
/// <param name="Name">The collection's property name, for error messages.</param>
/// <param name="Child">The child's table (its view; the row scope maps it to the stored table).</param>
/// <param name="ChildColumn">One-to-many: the child's reference column that holds the owner's key. Null for a many-to-many collection, which the row scope resolves through the link table.</param>
/// <param name="OwnerColumn">The owner's key column.</param>
/// <param name="OwnerEntity">The owner class's CLR name, to find the link table of a many-to-many collection.</param>
/// <param name="Condition">The inner condition over the child's columns, or null.</param>
/// <param name="Rows">What makes a child visible beyond the scope: not soft-deleted; the row scope adds the child's read filters.</param>
internal sealed record SpoCollectionPredicate(SpoCollectionKind Kind, string Name, SchemaTable Child, string? ChildColumn, string OwnerColumn,
    string OwnerEntity, SpoPredicate? Condition, SpoPredicate? Rows) : SpoPredicate
{
    /// <summary>For <see cref="SpoCollectionKind.Count"/>: the operator.</summary>
    public SpoComparisonOperator CountOperator { get; init; }

    /// <summary>For <see cref="SpoCollectionKind.Count"/>: the constant.</summary>
    public int CountValue { get; init; }

    /// <summary>Set by the row scope of a view definition in company mode: company-owned child rows need an owner that is company-owned too.</summary>
    internal bool NeedsCompanyOwner { get; init; }

    /// <summary>The bound expression of a registered aggregate over this node's child rows.</summary>
    internal SpoValueExpression? RegisteredAggregate { get; init; }

    /// <summary>The stored child column read by a scalar aggregate.</summary>
    internal string? AggregateColumn { get; init; }

    /// <summary>The value compared with the scalar result. A null value is an explicit null test.</summary>
    internal object? AggregateLimit { get; init; }

    /// <summary>The link table of a many-to-many collection, with its owner and item columns; set by the row scope.</summary>
    public SchemaTable? Link { get; init; }

    /// <summary>The link table's column that holds the owner's key.</summary>
    public string? LinkOwnerColumn { get; init; }

    /// <summary>The link table's column that holds the child's key.</summary>
    public string? LinkItemColumn { get; init; }

    /// <summary>The child's key column, for a many-to-many collection.</summary>
    public string? ChildKey { get; init; }

    /// <summary>The scope and filters of the child, built by the row scope; its first conjuncts are the tenant and company scope.</summary>
    public SpoPredicate? Where { get; init; }

    /// <summary>The scope of the link table's rows, built by the row scope.</summary>
    public SpoPredicate? LinkWhere { get; init; }

    /// <summary>True once the row scope built <see cref="Where"/>; the renderer refuses a node without it.</summary>
    public bool Scoped { get; init; }
}
