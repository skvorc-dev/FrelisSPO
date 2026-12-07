namespace Frelis.SPO.Abstractions.Schema;

/// <summary>What one term of a <see cref="SchemaIndexCondition"/> asks of its column.</summary>
public enum SchemaIndexOperator
{
    /// <summary>The column has a value (<c>IS NOT NULL</c>).</summary>
    IsNotNull,

    /// <summary>The column equals the constant.</summary>
    Equal,

    /// <summary>The column differs from the constant.</summary>
    NotEqual,

    /// <summary>The column has no value (<c>IS NULL</c>): the live rows of a table with a legacy delete marker (D-135).</summary>
    IsNull,
}
