using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Core.Audit;
using Frelis.SPO.Core.Query;
using Frelis.SPO.Core.Sql;

namespace Frelis.SPO.Core.ObjectSpace;

// Card P1.F14.6 (D-88, D-178): what the security package needs of an ordinary ObjectSpace beyond the seams. Its query filter reads what the ObjectSpace knows of the
// context, so the seams make sure the knowledge is there; a class the context may not read at all is refused before any statement; and the package's own checks
// (who may change security data, the commit's re-check) read the security tables through the committing ObjectSpace without the context's filters.
internal sealed partial class SpoObjectSpace
{
    // How many of the package's own reads are running; the ObjectSpace is used by one call at a time, so a plain counter is enough.
    private int elevation;
    private RowScope? elevatedScope;
    // The same for reads that make tracked objects: the rows are found without the query filters, the field accesses stay (see ElevateRows).
    private int rowElevation;

    // The tenant and company scope without the query filters and field accesses: the scope of the package's own reads (see Elevate).
    private RowScope ElevatedScope => elevatedScope ??= RowScope.For(model, Context, null, null);

    private RowScope RowElevatedScope => (rare ??= new()).RowElevatedScope ??= RowScope.For(model, Context, null, BaseScope.Grants);

    /// <summary>
    /// Forgets what the seams answered from the context's security knowledge: the query-filter answers, the field grants, the read grants and the gate evaluators
    /// (card P1.F14.6b). The security package calls it when it installs newer knowledge, so the next statement, and the write gates of the commit that is running,
    /// ask again and use the rule as it is now.
    /// </summary>
    internal void ForgetSecurityAnswers()
    {
        var current = scope;
        current?.Seam?.Forget();
        current?.Grants?.Forget();
        gateEvaluators = null;
        securityAnswersForgotten++;
    }

    // How often the answers were forgotten: a set statement compares it to know whether what it was decided on still holds.
    private int securityAnswersForgotten;

    /// <summary>
    /// Until the returned scope is disposed, the statements of this ObjectSpace carry the tenant and company scope but none of the data layer's query filters or
    /// field accesses, and no class is refused for lacking a read grant. Only the security package calls it, around its own reads of the security tables
    /// inside a hook or the commit's re-check (card P1.F14.6), so that a context's filters never decide who may change security data.
    /// </summary>
    /// <remarks>Internal and never reachable from application code. The package reads projections and its own sealed classes in it, so no application hook runs elevated.
    /// The classes of the security package have no global filters, which the elevated scope also leaves out.</remarks>
    internal Elevated Elevate()
    {
        elevation++;
        return new Elevated(this, rowsOnly: false);
    }

    /// <summary>
    /// Like <see cref="Elevate"/>, but the field accesses stay: a field the context may not read is withheld in the objects that are read. For reads that
    /// give tracked objects to an ObjectSpace of the application, where <see cref="GetOriginalValue"/> would show it otherwise.
    /// </summary>
    internal Elevated ElevateRows()
    {
        rowElevation++;
        return new Elevated(this, rowsOnly: true);
    }

    /// <summary>The end of one elevated read (<see cref="Elevate"/>, <see cref="ElevateRows"/>).</summary>
    internal readonly struct Elevated : IDisposable
    {
        private readonly SpoObjectSpace space;
        private readonly bool rowsOnly;

        internal Elevated(SpoObjectSpace space, bool rowsOnly)
        {
            this.space = space;
            this.rowsOnly = rowsOnly;
        }

        /// <summary>Ends the elevated read.</summary>
        public void Dispose()
        {
            // Never below zero, so a second Dispose of the same value cannot lift the read-grant check for the next statement.
            if (space is null)
                return;
            if (rowsOnly && space.rowElevation > 0)
                space.rowElevation--;
            else if (!rowsOnly && space.elevation > 0)
                space.elevation--;
        }
    }

    /// <summary>
    /// Opens the connection now when it is not open yet, so the security guard has refreshed the context's knowledge (card P1.F14.5) before a seam that reads
    /// it is asked. Nothing for a system or remote ObjectSpace, one without security, or one already open.
    /// </summary>
    internal void EnsureContextKnown()
    {
        if (opened is null && remote is null && GuardedContext is not null)
            _ = connection;
    }

    /// <summary>
    /// A direct read of <paramref name="info"/> (a query, a find, a read by key) by a context that holds no read grant for the class at all is refused here, before
    /// any statement (D-178 (1)): <see cref="SpoAccessDeniedException"/> with <see cref="SpoAccessDeniedException.TypeNotGranted"/>. A reference or an include of
    /// the class does not come here; the query filter gives it no rows.
    /// </summary>
    private void CheckReadGranted(EntityInfo info)
    {
        RefuseRestrictedFileRead(info); // card P1.F5d.8: a rule on an owner holds for its files too
        if (elevation <= 0 && rowElevation <= 0 && !IsSystem && rowScope.Seam is { } seam && !seam.GrantsRead(info))
            throw new SpoAccessDeniedException(info.Metadata.ClrName);
    }

    // Card P1.F18.29: every class a join reads needs the read grant, as a query of it would; checked before any statement.
    private void CheckJoinedReadGranted(Frelis.SPO.Core.Query.Projection? projection)
    {
        foreach (var joined in projection?.JoinedEntities ?? [])
            CheckReadGranted(joined);
    }

    private sealed record ProjectedCompany(int Side, int Ordinal)
    {
        public Dictionary<Guid, int> Counts { get; } = [];
    }

    private sealed class ProjectionCompanies(int valueCount, List<ProjectedCompany> columns)
    {
        public IReadOnlyDictionary<Guid, int>? CountsFor(int side) => columns.Find(column => column.Side == side)?.Counts;

        public IReadOnlyList<object?> Read(IReadOnlyList<object?> row)
        {
            var values = new object?[valueCount];
            var source = 0;
            var output = 0;
            foreach (var column in columns)
            {
                while (source < column.Ordinal)
                    values[output++] = row[source++];
                source++; // the appended company column
            }
            while (output < values.Length)
                values[output++] = row[source++];
            return values;
        }

        public void Count(IReadOnlyList<object?> row)
        {
            foreach (var column in columns)
                if (row[column.Ordinal] is Guid company)
                    column.Counts[company] = column.Counts.GetValueOrDefault(company) + 1;
        }
    }

    // Company values are appended to each audited side's own result segment and removed before shaping the caller's result.
    private ProjectionCompanies? AddProjectionCompanies(EntityInfo info, Projection? projection, ref SpoQuery scoped)
    {
        if (scoped.Distinct || scoped.Grouping is not null
            || (!NeedsRowCompanyForReadAudit(info) && projection?.JoinedEntities.Any(NeedsRowCompanyForReadAudit) != true))
            return null;

        var columns = new List<ProjectedCompany>();
        var ordinal = 0;
        var visible = 0;
        scoped = AppendCompany(scoped, info, 0);
        if (scoped.Join is { } first)
        {
            var types = projection?.JoinedEntities;
            scoped = scoped with { Join = first with { Inner = AppendCompany(first.Inner, TypeAt(0), 1) } };
            if (scoped.MoreJoins is { Count: > 0 } more)
                scoped = scoped with { MoreJoins = [.. more.Select((join, i) => join with { Inner = AppendCompany(join.Inner, TypeAt(i + 1), i + 2) })] };

            EntityInfo? TypeAt(int index) => types is not null && index < types.Count ? types[index] : null;
        }
        if (columns.Count == 0)
            return null;
        scoped = scoped with { Render = null };
        return new ProjectionCompanies(visible, columns);

        SpoQuery AppendCompany(SpoQuery side, EntityInfo? type, int position)
        {
            var count = side.Columns?.Count ?? side.Table.Columns.Count;
            visible += count;
            ordinal += count;
            if (type is null || !NeedsRowCompanyForReadAudit(type) || side.Table.CompanyColumn is not { } company)
                return side;
            columns.Add(new ProjectedCompany(position, ordinal++));
            var selected = side.Columns ?? [.. side.Table.Columns.Select(static column => column.Name)];
            return side with { Columns = [.. selected, company] };
        }
    }

    // A projection may expose several audited classes in one physical read. If one record fails, later class records also remain owed.
    private ValueTask RecordProjectionReadAuditAsync(bool async, EntityInfo info, Projection? projection,
        SpoQuery query, string accessKind, int rowCount, IReadOnlyList<string>? keys, CancellationToken ct, ProjectionCompanies? companies = null)
    {
        if (model.AuditReadTable is null)
            return ValueTask.CompletedTask;
        if (companies is null && projection is not { JoinedEntities.Count: > 0 })
            return RecordReadAuditAsync(async, info, accessKind, query.Where, rowCount, keys, ct);
        var entries = PrepareProjectionReadAudits(info, projection, query, accessKind, rowCount, keys, companies);
        return RecordReadAuditBatchAsync(async, connection, ReadAuditTransaction, model.ReadAuditChannel, entries, ct);
    }

    private List<ReadAuditRecord> PrepareProjectionReadAudits(EntityInfo info, Projection? projection, SpoQuery query,
        string accessKind, int rowCount, IReadOnlyList<string>? keys, ProjectionCompanies? companies = null)
    {
        var entries = new List<ReadAuditRecord>();
        AddSide(info, query.Where, keys, 0);
        if (projection is { JoinedEntities.Count: > 0 })
        {
            var joins = SqlRenderer.Joins(query).ToList();
            for (var i = 0; i < projection.JoinedEntities.Count && i < joins.Count; i++)
                AddSide(projection.JoinedEntities[i], joins[i].Inner.Where, null, i + 1);
        }
        return entries;

        void AddSide(EntityInfo type, SpoPredicate? predicate, IReadOnlyList<string>? sideKeys, int side)
        {
            if (!AuditsReads(type))
                return;
            var filterText = FilterTextWriter.Format(accessKind, predicate);
            if (rowCount == 0 || companies?.CountsFor(side) is not { } counts)
            {
                AddCompanyScopedReadAudits(entries, type, filterText, rowCount, sideKeys);
                return;
            }
            foreach (var (company, count) in counts)
                entries.Add(ReadAuditRecorder.Prepare(model, context, SystemReason, type.Metadata.Id.Value, type.Metadata.ClrName,
                    filterText, count, null, company, explicitCompany: true));
        }
    }
}
