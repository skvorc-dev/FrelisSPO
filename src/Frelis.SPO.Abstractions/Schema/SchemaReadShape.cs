namespace Frelis.SPO.Abstractions.Schema;

/// <summary>
/// The tables a read of a class of a hierarchy with own tables joins (D-84, card P1.F2b.6): the root table first, then the own tables of
/// the class's chain, which every object of the class has a row in, then the own tables of its descendants, which only some objects have.
/// </summary>
/// <remarks>
/// Internal: only Core builds it, from the model. The table that carries it lists the columns of every level, root first; the renderer
/// qualifies each column with its level's alias, joins every level to the root on the key, and leaves out a join none of whose columns a
/// statement uses. Column names may repeat across the descendants' tables; a name is looked up root first, so a condition or an order
/// always names a column of the class's own chain.
/// </remarks>
/// <param name="Levels">The joined tables, root first.</param>
/// <param name="LevelOfColumn">Per column of the table that carries the shape: the index in <paramref name="Levels"/> that stores it.</param>
internal sealed record SchemaReadShape(IReadOnlyList<SchemaReadLevel> Levels, IReadOnlyList<int> LevelOfColumn);

/// <summary>One table of a <see cref="SchemaReadShape"/>.</summary>
/// <param name="Table">The table.</param>
/// <param name="Required">Whether every row of the read has a row here (an INNER JOIN), or only some (a LEFT JOIN).</param>
internal sealed record SchemaReadLevel(SchemaTable Table, bool Required);
