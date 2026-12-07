using Frelis.SPO.Abstractions.Schema;

namespace Frelis.SPO.Abstractions.Query;

/// <summary>One <c>LEFT JOIN</c> of a query with the table a reference path reaches (card P1.F18.2).</summary>
/// <remarks>
/// A column of the joined table is named in the query as <c>Path.Column</c> (for example <c>Customer.Country.Name</c>) and is always
/// read as nullable. Joins are listed parents first; the query needs an alias. <see cref="On"/> carries the conditions of the joined
/// side, such as its row scope, which a tenant or company table needs, and "not deleted" on the inverse side of a one-to-one; a
/// table that needs a scope and has none is refused, never joined unscoped.
/// </remarks>
/// <param name="Path">The reference path, the property names joined with dots: <c>Customer</c>, <c>Customer.Country</c>.</param>
/// <param name="Parent">The path whose table holds <paramref name="ParentColumn"/>, or null for the query's own table.</param>
/// <param name="ParentColumn">The join column on the parent side: the reference column, or the parent's key on an inverse side.</param>
/// <param name="Table">The joined table.</param>
/// <param name="Column">The join column on the joined side: its key, or the dependent's reference column on an inverse side.</param>
/// <param name="On">Extra conditions on the joined table's own columns, or null.</param>
/// <param name="Scoped">True once the ObjectSpace's row scope (tenant, companies, read filters) built <paramref name="On"/> (card P1.F18.10); the renderer refuses a join that did not pass there, so no path can run unfiltered.</param>
internal sealed record SpoReferenceJoin(string Path, string? Parent, string ParentColumn, SchemaTable Table, string Column, SpoPredicate? On = null, bool Scoped = false)
{
    // The logical target class's table, kept when row scoping replaces Table with its physical read source.
    internal SchemaTable? HierarchyTarget { get; init; }
}
