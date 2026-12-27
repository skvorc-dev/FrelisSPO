namespace Frelis.SPO.Abstractions.Query;

/// <summary>Options of one raw SQL read (D-136, card P1.F21.3a; experimental, D-64): what the caller explicitly accepts, and which tables the statement reads.</summary>
/// <remarks>Raw SQL is a trust boundary. Nothing here weakens the rule that values are parameters.</remarks>
public sealed class SpoSqlOptions
{
    /// <summary>
    /// Accepts that the statement goes around what the model enforces on rows: in tenant or company mode only a system ObjectSpace bound to a
    /// tenant may, and with registered query filters, a named global filter or field access any ObjectSpace may. Needs <see cref="Reason"/>.
    /// An accepted read is recorded (tables, reason, a hash of the text, the row count) and traced as a warning with the reason.
    /// </summary>
    public bool AcceptUnfiltered { get; init; }

    /// <summary>Why the unfiltered read is accepted; required with <see cref="AcceptUnfiltered"/>. Never put a value in it.</summary>
    public string? Reason { get; init; }

    /// <summary>
    /// The model classes the statement reads, <c>[typeof(Invoice), typeof(Customer)]</c>. FrankenSPO does not parse the SQL: this is the caller's
    /// statement, reported with the read and used by later steps (audit of reads). Optional in this step.
    /// The options take a read-only snapshot of this list when assigned.
    /// </summary>
    public IReadOnlyList<Type>? Tables
    {
        get;
        init => field = value is null ? null : Array.AsReadOnly(value.ToArray());
    }

    /// <summary>
    /// Accepts a raw read on a provider that cannot make the database refuse writes during it (SQL Server): only the keyword check guards the
    /// statement then. Without it such a read is refused (<c>SPO1180</c>). Providers that can (SQLite, PostgreSQL) ignore it.
    /// </summary>
    public bool AcceptNotEnforcedReadOnly { get; init; }
}
