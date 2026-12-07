namespace Frelis.SPO.Core.Migrations;

/// <summary>Why the migration scaffolder cannot express a change of the model (card P1.F9.4b).</summary>
public enum SpoScaffoldRefusalKind
{
    /// <summary>The storage type, its format, or the decimal precision or scale of a property changed.</summary>
    TypeChange,

    /// <summary>A property that accepted null does not any more.</summary>
    NullabilityNarrowed,

    /// <summary>The declared length of a text property became shorter, or a length was added to a property without one.</summary>
    LengthNarrowed,

    /// <summary>
    /// The primary key, a key column, or the columns of a link table changed; or a table with a key the database generates
    /// (<c>[SpoDatabaseKey]</c>, D-135) is created, or a class switches to or from one: a migration cannot declare a generated key yet.
    /// </summary>
    KeyChange,

    /// <summary>A reference of a property that stays, or of one that is removed, changed.</summary>
    ForeignKeyChange,

    /// <summary>A sequential property (<c>[SpoSequential]</c>) was added, removed or changed.</summary>
    SequentialChange,

    /// <summary>A stored member of a text enum was removed or renamed, or its value changed.</summary>
    EnumMembersChange,

    /// <summary>The provider cannot run the operation, for example making a column nullable on SQLite (SPO1141).</summary>
    NotSupportedByProvider,

    /// <summary>
    /// The collation of a text property (<c>[SpoCollation]</c>, D-154) was added, removed or changed. SQLite keeps a column's collation in
    /// the table's declaration, so the change needs a table rebuild and an index rebuild, which a migration does not do yet. A new column
    /// or table may have one. Experimental (D-64).
    /// </summary>
    CollationChange,

    /// <summary>A table that is there moved to another database schema (D-135). Move it by hand, in raw SQL. Experimental (D-64).</summary>
    SchemaChange,
}
