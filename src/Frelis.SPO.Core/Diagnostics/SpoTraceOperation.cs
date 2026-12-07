namespace Frelis.SPO.Core.Diagnostics;

/// <summary>What the ObjectSpace was doing when a statement ran; not the SQL verb (a soft delete is a <see cref="Delete"/> that runs an UPDATE).</summary>
public enum SpoTraceOperation
{
    /// <summary>Reading one object by its key: get by key, reload, and the checks a commit makes by key.</summary>
    Get = 0,

    /// <summary>A query: a list, a single object by predicate, a count, an existence check, an aggregate, a refresh.</summary>
    Query = 1,

    /// <summary>Loading associated objects: <c>Load</c>, and the includes of a query.</summary>
    Load = 2,

    /// <summary>Inserting a new object's row.</summary>
    Insert = 3,

    /// <summary>Updating a changed object's row, including a restore.</summary>
    Update = 4,

    /// <summary>Deleting an object: a soft delete, a real delete or a purge.</summary>
    Delete = 5,

    /// <summary>A statement that creates the model's tables.</summary>
    Schema = 6,

    /// <summary>A raw SQL statement of the application (D-136).</summary>
    Raw = 7,
}
