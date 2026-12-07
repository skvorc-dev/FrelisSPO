using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Abstractions.Schema;

namespace Frelis.SPO.Core.Sql;

/// <summary>The value a bulk <c>SET</c> gives a column (card P1.F22.1): a constant, a column of the same row, integer arithmetic or <c>??</c>.</summary>
internal abstract record BulkValue;

/// <summary>A constant or captured value, already coerced to the stored type; it travels as a parameter. <c>null</c> renders <c>NULL</c>.</summary>
internal sealed record BulkConstant(object? Value) : BulkValue;

/// <summary>A column of the row the statement changes.</summary>
internal sealed record BulkColumn(string Column) : BulkValue;

/// <summary><c>(left op right)</c> with <c>+</c>, <c>-</c> or <c>*</c>.</summary>
internal sealed record BulkBinary(char Operator, BulkValue Left, BulkValue Right) : BulkValue;

/// <summary><c>COALESCE(left, right)</c>.</summary>
internal sealed record BulkCoalesce(BulkValue Left, BulkValue Right) : BulkValue;

/// <summary>One <c>column = value</c> of a bulk update.</summary>
internal sealed record BulkAssignment(string Column, BulkValue Value);

/// <summary>
/// One set-based statement and what must run before it (D-137): an update with <paramref name="Sets"/>, or a delete without them. The
/// <paramref name="Where"/> carries the row scope of <paramref name="Table"/> (tenant, companies, filters); each of
/// <paramref name="Before"/> is a delete of link rows with the scope of its own table.
/// </summary>
internal sealed record BulkCommand(SchemaTable Table, SpoPredicate? Where, IReadOnlyList<BulkAssignment>? Sets, IReadOnlyList<(SchemaTable Table, SpoPredicate Where)> Before)
{
    /// <summary>
    /// The statements on the other tables of a hierarchy class (card P1.F2b.10, D-84), run in order after <see cref="Before"/> and before
    /// the main statement, whose row count is the call's: an update or delete each, selecting the same rows by key.
    /// </summary>
    public IReadOnlyList<BulkStatement> Leading { get; init; } = [];
}

/// <summary>One set-based <c>UPDATE</c> (with <paramref name="Sets"/>) or <c>DELETE</c> of a <see cref="BulkCommand"/> besides its main statement.</summary>
internal sealed record BulkStatement(SchemaTable Table, SpoPredicate? Where, IReadOnlyList<BulkAssignment>? Sets);
