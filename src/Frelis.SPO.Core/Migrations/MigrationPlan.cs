using Frelis.SPO.Abstractions.Migrations;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.Resources;
using Frelis.SPO.Core.Sql;

namespace Frelis.SPO.Core.Migrations;

/// <summary>The checked, ordered migrations of a model (D-68, MG-04). Nothing here runs a migration.</summary>
/// <remarks>
/// <see cref="Migrations"/> is the order they will be applied in: streams in module registration order with the application's
/// stream last, each by ascending version. Every failure is a <see cref="SpoModelException"/> that names streams, versions and
/// migration names, never SQL or values.
/// </remarks>
internal sealed class MigrationPlan
{
    private MigrationPlan(IReadOnlyList<PlannedMigration> migrations) => Migrations = migrations;

    public static MigrationPlan Empty { get; } = new([]);

    /// <summary>The same plan with its migrations replaced one for one (card P1.F10.15: a tenant switch that also converts module tables).</summary>
    internal MigrationPlan With(IReadOnlyList<PlannedMigration> migrations) => new(migrations);

    public IReadOnlyList<PlannedMigration> Migrations { get; }

    /// <summary>Checks the registrations and builds the plan.</summary>
    /// <param name="registrations">The registered migrations.</param>
    /// <param name="streams">The known streams in application order: modules in registration order, then the application's.</param>
    /// <param name="tablePrefix">The application table prefix, which counts toward the provider's length limit.</param>
    /// <param name="maxIdentifierLength">The provider's identifier limit (D-60).</param>
    /// <param name="guidFormat">The model's stored form of a <see cref="Guid"/>, for the operations on FrankenSPO's own tables (D-87).</param>
    /// <param name="liftFor">
    /// In tenant mode, a new lift for a stream whose plain migrations take the tenant shape (a module stream, card P1.F10.15), or null for a
    /// stream that keeps its operations; null for none.
    /// </param>
    public static MigrationPlan Build(IReadOnlyList<SpoMigrationRegistration> registrations, IReadOnlyList<string> streams, string? tablePrefix, int maxIdentifierLength,
        SpoGuidFormat guidFormat = default, Func<string, ModuleTenantLift?>? liftFor = null)
    {
        if (registrations.Count == 0)
            return Empty;

        var order = streams.Select((stream, i) => (stream, i)).ToDictionary(x => x.stream, x => x.i, StringComparer.Ordinal);
        var seen = new HashSet<(string, long)>();
        var planned = new List<PlannedMigration>();
        var lifts = new Dictionary<string, ModuleTenantLift?>(StringComparer.Ordinal);
        foreach (var registration in registrations.OrderBy(r => order.GetValueOrDefault(r.Stream, int.MaxValue)).ThenBy(r => r.Stream, StringComparer.Ordinal).ThenBy(r => r.Version))
        {
            if (!order.ContainsKey(registration.Stream))
                throw Fail(SpoModelException.MigrationUnknownStream, CoreMessages.ModelMigrationUnknownStream(registration.Stream, registration.Name));
            if (!seen.Add((registration.Stream, registration.Version)))
                throw Fail(SpoModelException.MigrationDuplicateVersion, CoreMessages.ModelMigrationDuplicateVersion(registration.Stream, registration.Version));

            var operations = registration.Migration.GetOperations();
            ValidateNames(operations, tablePrefix, maxIdentifierLength);
            // The counter table stores the entity id, and a tenant or company switch its column, in the model's Guid format, which the
            // migration's author never names.
            foreach (var operation in operations)
                if (operation.Kind is SpoMigrationOperationKind.ResetSequence or SpoMigrationOperationKind.EnableTenantMode or SpoMigrationOperationKind.DisableTenantMode
                    or SpoMigrationOperationKind.MarkCompanyOwned or SpoMigrationOperationKind.UnmarkCompanyOwned or SpoMigrationOperationKind.EnableCompanyMode
                    or SpoMigrationOperationKind.DisableCompanyMode)
                    operation.GuidFormat = guidFormat.ToString();
            if (!registration.AllowDataLoss && operations.Any(o => o.LosesData))
                throw Fail(SpoModelException.MigrationDataLossNotAllowed, CoreMessages.ModelMigrationDataLossNotAllowed(Describe(registration)));
            // Card P1.F10.15: the checksum is the one of the operations as written, so a module migration has one checksum in every mode.
            var checksum = MigrationChecksum.Compute(operations);
            IReadOnlyList<SpoMigrationOperation>? plain = null;
            if (liftFor is not null)
            {
                if (!lifts.TryGetValue(registration.Stream, out var lift))
                    lifts[registration.Stream] = lift = liftFor(registration.Stream);
                if (lift is not null)
                    (plain, operations) = (operations, lift.Lift(operations));
            }
            planned.Add(new(registration.Stream, registration.Version, registration.Name, registration.AfterStream, registration.AfterVersion,
                registration.AllowDataLoss, operations, checksum) { PlainOperations = plain });
        }

        var byKey = planned.ToDictionary(p => (p.Stream, p.Version));
        foreach (var migration in planned)
            if (migration.AfterStream is { } afterStream && !byKey.ContainsKey((afterStream, migration.AfterVersion!.Value)))
                throw Fail(SpoModelException.MigrationDependencyMissing,
                    CoreMessages.ModelMigrationDependencyMissing(Describe(migration), afterStream + ":" + migration.AfterVersion));

        CheckCycles(planned, byKey);

        // Acyclic, so what is left is a dependency on a migration the order applies later (a later stream).
        var position = planned.Select((p, i) => (p.Stream, p.Version, i)).ToDictionary(x => (x.Stream, x.Version), x => x.i);
        for (var i = 0; i < planned.Count; i++)
        {
            var migration = planned[i];
            if (migration.AfterStream is { } afterStream && position[(afterStream, migration.AfterVersion!.Value)] > i)
                throw Fail(SpoModelException.MigrationDependencyAppliedLater,
                    CoreMessages.ModelMigrationDependencyAppliedLater(Describe(migration), afterStream + ":" + migration.AfterVersion));
        }

        return new(planned);
    }

    // Edges: each migration depends on the previous one of its stream and on its After target. A depth-first search finds a cycle.
    private static void CheckCycles(List<PlannedMigration> planned, Dictionary<(string Stream, long Version), PlannedMigration> byKey)
    {
        var previous = new Dictionary<(string, long), PlannedMigration>();
        PlannedMigration? last = null;
        foreach (var migration in planned)
        {
            if (last is not null && last.Stream == migration.Stream)
                previous[(migration.Stream, migration.Version)] = last;
            last = migration;
        }

        IEnumerable<PlannedMigration> Dependencies(PlannedMigration migration)
        {
            if (previous.TryGetValue((migration.Stream, migration.Version), out var before))
                yield return before;
            if (migration.AfterStream is { } stream)
                yield return byKey[(stream, migration.AfterVersion!.Value)];
        }

        var state = new Dictionary<PlannedMigration, bool>(); // false = on the current path, true = done
        var path = new List<PlannedMigration>();

        void Visit(PlannedMigration migration)
        {
            if (state.TryGetValue(migration, out var done))
            {
                if (!done)
                {
                    var cycle = path.SkipWhile(p => p != migration).Append(migration);
                    throw Fail(SpoModelException.MigrationDependencyCycle, CoreMessages.ModelMigrationDependencyCycle(string.Join(" -> ", cycle.Select(Describe))));
                }
                return;
            }
            state[migration] = false;
            path.Add(migration);
            foreach (var dependency in Dependencies(migration))
                Visit(dependency);
            path.RemoveAt(path.Count - 1);
            state[migration] = true;
        }

        foreach (var migration in planned)
            Visit(migration);
    }

    private static void ValidateNames(IReadOnlyList<SpoMigrationOperation> operations, string? tablePrefix, int maxLength)
    {
        void Table(string? name)
        {
            if (string.IsNullOrEmpty(name))
                return;
            // D-135: a table in a named schema is keyed schema.table; the prefix belongs to the table's own name.
            if (QualifiedName.SchemaOf(name) is { } schema)
                Check(schema);
            Check((tablePrefix ?? string.Empty) + QualifiedName.Bare(name));
        }

        void Other(string? name)
        {
            if (!string.IsNullOrEmpty(name))
                Check(name);
        }

        void Check(string name)
        {
            try
            {
                _ = new SqlIdentifier(name, maxLength);
            }
            catch (ArgumentException)
            {
                throw Fail(SpoModelException.InvalidName, CoreMessages.ModelInvalidName(name));
            }
        }

        foreach (var operation in operations)
        {
            Table(operation.Table);
            // A rename changes a table name, a column name otherwise.
            if (operation.Kind == SpoMigrationOperationKind.RenameTable)
                Table(QualifiedName.Of(operation.Schema, operation.NewName!)); // Safe: a rename names the new table.
            else
                Other(operation.NewName);
            Other(operation.Name);
            Other(operation.Column?.Name);
            foreach (var column in operation.Columns)
                Other(column.Name);
            foreach (var key in operation.KeyColumns)
                Other(key);
            foreach (var foreignKey in operation.ForeignKeys)
            {
                Table(foreignKey.ReferencedTable);
                foreach (var column in foreignKey.Columns.Concat(foreignKey.ReferencedColumns))
                    Other(column);
            }
            foreach (var column in operation.UniqueKeys.SelectMany(u => u))
                Other(column);
            foreach (var table in operation.Tables.Concat(operation.Links))
                Table(table);
            foreach (var term in operation.Condition?.Terms ?? [])
                Other(term.Column);
        }
    }

    private static string Describe(SpoMigrationRegistration registration) => $"{registration.Stream}:{registration.Version} {registration.Name}";

    private static string Describe(PlannedMigration migration) => $"{migration.Stream}:{migration.Version} {migration.Name}";

    private static SpoModelException Fail(string code, string message) => new(code, message);
}
