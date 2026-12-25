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
/// <param name="Operator">The operator.</param>
/// <param name="Left">The left side.</param>
/// <param name="Right">The right side.</param>
/// <param name="RangeChecked">The application wrote it, so its result must fit (#557); false for what FrankenSPO adds, the version increment.</param>
internal sealed record BulkBinary(char Operator, BulkValue Left, BulkValue Right, bool RangeChecked = false) : BulkValue;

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

    /// <summary>
    /// The columns of <see cref="Table"/> the main statement returns for each row it changes (card P1.F22.3), in this order; null for none. The
    /// audit of a bulk call needs the keys of the rows that changed.
    /// </summary>
    public IReadOnlyList<string>? Returning { get; init; }
}

/// <summary>What a bulk statement that returns rows reports: how many rows it changed and the returned values of the first of them.</summary>
/// <param name="Affected">The rows the main statement changed.</param>
/// <param name="Rows">One array per returned row, in the order of <see cref="BulkCommand.Returning"/>, at most the number the caller asked to keep.</param>
internal sealed record BulkOutcome(int Affected, IReadOnlyList<object?[]> Rows);

/// <summary>One set-based <c>UPDATE</c> (with <paramref name="Sets"/>) or <c>DELETE</c> of a <see cref="BulkCommand"/> besides its main statement.</summary>
internal sealed record BulkStatement(SchemaTable Table, SpoPredicate? Where, IReadOnlyList<BulkAssignment>? Sets);
