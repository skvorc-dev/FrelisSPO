namespace Frelis.SPO.Generators.Registry;

/// <summary>The kind of one record of the id registry file (card P1.F2c-2.1a): an entity's id, or a field's number.</summary>
internal enum IdRecordKind
{
    /// <summary>An entity id, or a shared base class keyed by its CLR name.</summary>
    Entity,

    /// <summary>A field number of one owner.</summary>
    Field,
}

/// <summary>Whether the id or the number is in use, or was retired: a retired record stays, so its value is never handed out again (D-97).</summary>
internal enum IdRecordStatus
{
    /// <summary>In use by the code of the solution.</summary>
    Active,

    /// <summary>No longer in the code; the id or number is never reused.</summary>
    Retired,
}

/// <summary>One record of the id registry file. Records compare by value, so an unchanged file keeps the pipeline step cached.</summary>
internal abstract record IdRecord
{
    /// <summary>Which kind of record this is; the reader and the writer switch on it.</summary>
    public abstract IdRecordKind Kind { get; }
}

/// <summary>An entity's id: the stable GUID of <c>[SpoEntity]</c> in "D" form. A shared base class without an entity id of its own is keyed <c>clr:</c> + its full name.</summary>
/// <param name="Id">The GUID in "D" form, or 'clr:' + the class's full name for a shared base class.</param>
/// <param name="Class">The class's full name, nested classes dot-separated.</param>
/// <param name="Assembly">The simple name of the assembly that declares the class.</param>
/// <param name="Status">Whether the id is in use or retired.</param>
/// <param name="CreatedOn">The day the id was created, 'yyyy-MM-dd', or null when no day was recorded.</param>
/// <param name="TableSchema">The physical schema of a scaffolded entity, or null in an older or non-scaffolded record.</param>
/// <param name="TableName">The physical table of a scaffolded entity, or null together with <paramref name="TableSchema"/>.</param>
internal sealed record EntityIdRecord(string Id, string Class, string Assembly, IdRecordStatus Status, string? CreatedOn,
    string? TableSchema = null, string? TableName = null) : IdRecord
{
    /// <inheritdoc />
    public override IdRecordKind Kind => IdRecordKind.Entity;
}

/// <summary>A field number: unique over the owner's root, which spans the whole hierarchy (D-84).</summary>
/// <param name="Owner">The full name of the class whose field it was.</param>
/// <param name="Root">The full name of the root of the owner's hierarchy (the owner itself when it has no parent).</param>
/// <param name="Number">The field number from <c>[SpoField]</c>.</param>
/// <param name="Name">The property's name as the code had it.</param>
/// <param name="Status">Whether the number is in use or retired.</param>
/// <param name="RetiredOn">The day the field was retired, 'yyyy-MM-dd', or null while it is active.</param>
/// <param name="RootAssembly">
/// The simple name of the assembly that declares <paramref name="Root"/>. Null in a record of an older file: it then counts for
/// every root of that name (fail-closed), until a synchronize or the next write attributes it.
/// </param>
internal sealed record FieldIdRecord(string Owner, string Root, int Number, string Name, IdRecordStatus Status, string? RetiredOn, string? RootAssembly = null) : IdRecord
{
    /// <inheritdoc />
    public override IdRecordKind Kind => IdRecordKind.Field;
}
