namespace Frelis.SPO.Abstractions.Query;

/// <summary>Options of one raw SQL write, <c>ExecuteSql</c> (D-120 (4), card P1.F22.4; experimental, D-64): what the caller explicitly accepts, and which classes the statement changes.</summary>
/// <remarks>
/// Raw SQL is a trust boundary. Nothing here weakens the rule that values are parameters. A raw write does not stamp versions or modified
/// columns, does not run hooks and does not touch tracked objects.
/// </remarks>
public sealed class SpoSqlWriteOptions
{
    /// <summary>
    /// Accepts that the statement goes around what the model enforces on rows: in tenant or company mode only a system ObjectSpace bound to a
    /// tenant may, and with registered query filters, a named global filter, field access or a write gate any ObjectSpace may. Needs
    /// <see cref="Reason"/>. An accepted write is traced as a warning with the reason and a hash of the text.
    /// </summary>
    public bool AcceptUnfiltered { get; init; }

    /// <summary>
    /// Accepts that the statement writes no per-row audit entries: needed when a class in <see cref="Tables"/> (or a class below it) is at audit
    /// level <c>Changes</c> or higher. The call then writes one <c>RawWrite</c> audit entry in the statement's transaction (the tables, the reason,
    /// the rows affected and a hash of the statement text, never a value). Needs <see cref="Reason"/> and <see cref="Tables"/>: on a model with an
    /// audited class a raw write without <see cref="Tables"/> is refused, because the statement could change any of them.
    /// </summary>
    public bool AcceptUnaudited { get; init; }

    /// <summary>Why the unfiltered or unaudited write is accepted; required with <see cref="AcceptUnfiltered"/> and with <see cref="AcceptUnaudited"/>. Never put a value in it.</summary>
    public string? Reason { get; init; }

    /// <summary>
    /// The model classes the statement changes, <c>[typeof(Stock)]</c>. Frelis SPO does not parse the SQL: this is the caller's statement. A
    /// class that is marked security-relevant tells the security-change sinks after a write that changed rows.
    /// The options take a read-only snapshot of this list when assigned.
    /// </summary>
    public IReadOnlyList<Type>? Tables
    {
        get;
        init => field = value is null ? null : Array.AsReadOnly(value.ToArray());
    }
}
