using System.Text;
using System.Text.Json;
using Frelis.SPO.Abstractions.Migrations;
using Frelis.SPO.Abstractions.Providers;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.Resources;
using Frelis.SPO.Core.Sql;

namespace Frelis.SPO.Core.Migrations;

/// <summary>
/// Compares the model with the snapshot committed with the last migration and writes the next migration: a C# class in the authoring
/// form and the provider's SQL script (card P1.F9.4b, D-145). An API, no command-line tool (D-118 (9)).
/// </summary>
/// <remarks>
/// <para>
/// Classes and properties are matched by their stable IDs and field numbers (D-37), never by name: a changed table or column name is a
/// rename, and nothing is guessed. Covered: a new class, a removed class, a new and a removed property, a rename, a longer or removed
/// length, a property that starts to accept null (not on SQLite, SPO1141), and new, removed or changed indexes, also of many-to-many
/// link tables. A change it cannot express without losing data, such as a type change, is reported in
/// <see cref="SpoMigrationScaffoldResult.Refused"/>, never scaffolded.
/// </para>
/// <para>
/// It runs nothing and opens no connection: comparing with a live database is step F2c-2. The previous snapshot is the text of
/// <see cref="SpoModel.ExportSchemaSnapshot"/>, or of <see cref="SpoMigrationScaffoldResult.Snapshot"/>, as committed with the last migration.
/// </para>
/// </remarks>
public static class SpoMigrationScaffolder
{
    /// <summary>Scaffolds the migration from <paramref name="previousSnapshot"/> to the model of <paramref name="definition"/>.</summary>
    /// <param name="definition">The model.</param>
    /// <param name="provider">The provider the script is written for; its identifier limit names the indexes.</param>
    /// <param name="previousSnapshot">The snapshot committed with the last migration, or null for a database that has no table yet.</param>
    /// <param name="options">The stream, version and names of the migration.</param>
    /// <returns>The steps, the C# class, the script and the new snapshot; or what was refused.</returns>
    /// <exception cref="ArgumentException">An option is invalid, or the provider cannot write a migration script.</exception>
    /// <exception cref="SpoModelException">The previous snapshot cannot be read (SPO1143), or the model does not bind to the provider.</exception>
    public static SpoMigrationScaffoldResult Scaffold(SpoModelDefinition definition, ISpoProvider provider, string? previousSnapshot, SpoMigrationScaffoldOptions options)
    {
        ArgumentNullException.ThrowIfNull(definition);
        ArgumentNullException.ThrowIfNull(provider);
        ArgumentNullException.ThrowIfNull(options);
        options.Validate();
        if (provider is not IMigrationScriptProvider scripts)
            throw new ArgumentException("The provider cannot write a migration script.", nameof(provider));

        // Migrations name tables without the application prefix (D-56), so the model is compared as it is without one.
        var model = definition.Bind(provider, definition.Options with { TablePrefix = null, RequireTablePrefix = false, SchemaOnly = true });
        var next = new StreamSnapshot(options.Stream, model.Snapshot.Entities, model.Snapshot.Links)
        {
            TenantMode = model.Snapshot.TenantMode,
            CompanyMode = model.Snapshot.CompanyMode,
            Views = model.Snapshot.Views,
        };
        var previous = previousSnapshot is null ? new StreamSnapshot(options.Stream, []) : ReadPrevious(previousSnapshot, provider.MaxIdentifierLength);
        // D-88, P1.F10.3b-1: a migration that turns tenant mode on writes every other change in the plain shape and switches last, so
        // its new link tables come from the model as it is without the mode.
        var schema = next.TenantMode && !previous.TenantMode
            ? definition.Bind(provider, definition.Options with { TablePrefix = null, RequireTablePrefix = false, TenantMode = false, SchemaOnly = true }).Schema
            : model.Schema;
        var prefix = definition.Options.TablePrefix;
        // Compile the SELECTs in the real final shape, validating its names before emitting the prefix token.
        var finalViews = !string.IsNullOrEmpty(prefix) && model.Schema.Views.Count > 0
            ? definition.Bind(provider, definition.Options with { SchemaOnly = true }, tokenizeViewPrefix: true).Schema.Views
            : model.Schema.Views;
        var diff = new MigrationDiff(definition, schema, previous, next, provider.Name, provider.MaxIdentifierLength,
            Schema.SchemaBuilder.TenantColumn(definition.Options.NamingConvention, provider.MaxIdentifierLength),
            Schema.SchemaBuilder.CompanyColumn(definition.Options.NamingConvention, provider.MaxIdentifierLength), finalViews);
        diff.Run();
        // D-159, card P1.F10.5c-1: marking or unmarking a class that has a table, and switching the counter table's company column, run
        // on SQLite; PostgreSQL and SQL Server refuse them until card P1.F10.5c-2 (SPO1159, temporary).
        if (diff.SwitchesCompany && provider is not ICompanySwitchProvider)
            throw new SpoModelException(SpoModelException.CompanyModeIncomplete, Resources.CoreMessages.ModelCompanyModeIncomplete());
        var operations = diff.Operations;
        var refused = diff.Refused;
        // The provider decides what it can run: an operation it cannot express is refused here, at scaffold time, not at migrate time.
        if (refused.Count == 0)
            foreach (var operation in operations)
            {
                try
                {
                    _ = scripts.RenderScript([operation], prefix);
                }
                catch (Exception ex) when (ex is SpoMigrationOperationException or ArgumentException)
                {
                    var (entity, property, column) = diff.Origin(operation);
                    refused.Add(Refusal(SpoScaffoldRefusalKind.NotSupportedByProvider, entity, property, operation.Table, column, provider.Name));
                }
            }
        if (refused.Count > 0)
            return new SpoMigrationScaffoldResult(options.TypeName, [], refused, string.Empty, string.Empty, string.Empty);
        if (operations.Count == 0)
            return new SpoMigrationScaffoldResult(options.TypeName, [], [], string.Empty, string.Empty, string.Empty);

        var code = MigrationCodeWriter.Write(operations, options);
        var script = Script(scripts.RenderScript(operations, prefix), options, provider.Name, operations.Any(static o => o.LosesData));
        var snapshot = Encoding.UTF8.GetString(StreamSnapshotCodec.Write(next));
        return new SpoMigrationScaffoldResult(options.TypeName, operations, [], code, script, snapshot);
    }

    internal static SpoScaffoldRefusal Refusal(SpoScaffoldRefusalKind kind, string entity, string? property, string table, string? column, string provider) =>
        new(kind, entity, property, table, column, CoreMessages.ScaffoldChangeRefused(property is null ? entity : entity + "." + property, kind.ToString(), provider));

    private static string Script(IReadOnlyList<string> lines, SpoMigrationScaffoldOptions options, string provider, bool losesData)
    {
        var text = new StringBuilder();
        text.Append("-- FrankenSPO migration script: stream '").Append(options.Stream).Append("', version ").Append(options.Version)
            .Append(", '").Append(options.Name).Append("', for ").Append(provider).Append(".\n");
        text.Append("-- Scaffolded from the model for review. It writes no row to the migration history: Migrate records the migration when it applies it.\n");
        if (losesData)
            text.Append("-- This script loses data: it drops tables or columns.\n");
        foreach (var line in lines)
            text.Append(line).Append(line.StartsWith("--", StringComparison.Ordinal) ? "\n" : ";\n");
        return text.ToString();
    }

    // A snapshot from a file is outside input: it is read strictly and every name in it must be an identifier the provider accepts, so
    // nothing in it can reach the C# or the script except as a validated, quoted name.
    private static StreamSnapshot ReadPrevious(string json, int maxIdentifierLength)
    {
        try
        {
            var snapshot = StreamSnapshotCodec.Read(Encoding.UTF8.GetBytes(json));
            if (snapshot.Entities.Select(static e => e.Id).Distinct().Count() != snapshot.Entities.Count
                || snapshot.Links.Select(static l => l.Association).Distinct(StringComparer.Ordinal).Count() != snapshot.Links.Count)
                throw new InvalidDataException("An entity or a link is in the snapshot twice.");
            var ids = snapshot.Entities.Select(static e => e.Id).ToHashSet();
            foreach (var entity in snapshot.Entities)
            {
                TableName(entity.Table);
                var numbers = new HashSet<int>();
                foreach (var field in entity.Fields)
                {
                    Name(field.Column);
                    if (!numbers.Add(field.Number) || !Enum.TryParse<SpoStorageType>(field.StorageType, out var type) || !Enum.IsDefined(type)
                        || (field.Collation is not null && (type != SpoStorageType.String || !Text.TextCollation.IsValidName(field.Collation))))
                        throw new InvalidDataException("A field is invalid.");
                }
                if (entity.Fields.Select(static f => f.Column).Distinct(StringComparer.Ordinal).Count() != entity.Fields.Count)
                    throw new InvalidDataException("A column is in an entity twice.");
                void Fields(IEnumerable<int> list)
                {
                    if (!list.Any() || !list.All(numbers.Contains))
                        throw new InvalidDataException("A field number refers to no field.");
                }
                Fields(entity.PrimaryKey);
                foreach (var key in entity.ForeignKeys)
                {
                    Fields(key.Fields);
                    if (!ids.Contains(key.References))
                        throw new InvalidDataException("A foreign key refers to no entity.");
                }
                foreach (var key in entity.UniqueKeys.Concat(entity.Indexes))
                    Fields(key);
                foreach (var index in entity.IndexDefinitions)
                {
                    Fields(index.Fields);
                    if (index.Name is not null)
                        Name(index.Name);
                    foreach (var term in index.Condition)
                        if (!numbers.Contains(term.Field) || !Enum.TryParse<SchemaIndexOperator>(term.Operator, out var op) || !Enum.IsDefined(op))
                            throw new InvalidDataException("An index condition is invalid.");
                }
                foreach (var sequential in entity.Sequentials)
                    Name(sequential.Index);
            }
            foreach (var link in snapshot.Links)
            {
                TableName(link.Table);
                Name(link.FirstColumn);
                Name(link.SecondColumn);
                if (!ids.Contains(link.First) || !ids.Contains(link.Second))
                    throw new InvalidDataException("A link refers to no entity.");
            }
            var viewNames = new HashSet<string>(StringComparer.Ordinal);
            foreach (var view in snapshot.Views)
            {
                TableName(view.Name);
                if (!ids.Add(view.Id) || !viewNames.Add(view.Name))
                    throw new InvalidDataException("A view ID or name is in the snapshot twice.");
                if (view.Columns.Count == 0)
                    throw new InvalidDataException("A view has no columns.");
                var columns = new HashSet<string>(StringComparer.Ordinal);
                foreach (var column in view.Columns)
                {
                    Name(column.Name);
                    if (!columns.Add(column.Name) || !Enum.TryParse<SpoStorageType>(column.StorageType, out var type) || !Enum.IsDefined(type))
                        throw new InvalidDataException("A view column is invalid.");
                }
                foreach (var source in view.SourceTables)
                    TableName(source);
                foreach (var dependency in view.DependsOn)
                    TableName(dependency);
            }
            return snapshot;
        }
        catch (Exception ex) when (ex is JsonException or InvalidDataException or FormatException or ArgumentException or InvalidOperationException
            or KeyNotFoundException or OverflowException)
        {
            throw new SpoModelException(SpoModelException.ScaffoldSnapshotInvalid, CoreMessages.ScaffoldSnapshotInvalid, ex);
        }

        void Name(string name) => _ = new SqlIdentifier(name, maxIdentifierLength);

        // D-135: a table in a named schema is schema.table; each part is an identifier.
        void TableName(string key)
        {
            if (QualifiedName.SchemaOf(key) is { } schema)
                Name(schema);
            Name(QualifiedName.Bare(key));
        }
    }
}
