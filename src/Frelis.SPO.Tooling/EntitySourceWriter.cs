using System.Globalization;
using System.Text;
using System.Text.Json;

namespace Frelis.SPO.Tooling;

internal static class EntitySourceWriter
{
    internal static string Entity(SpoEntityScaffoldOptions options, EntityScaffoldPlan entity, string id, IReadOnlyDictionary<string, int> fields)
    {
        var source = new StringBuilder();
        source.AppendLine("using System;");
        source.AppendLine("using Frelis.SPO.Abstractions.Entities;");
        source.AppendLine("using Frelis.SPO.Abstractions.Metadata;");
        source.AppendLine();
        source.AppendLine($"namespace {options.Namespace};");
        source.AppendLine();

        var schema = entity.Table.Schema == options.DefaultSchema ? "" : ", Schema = " + Literal(entity.Table.Schema);
        source.AppendLine($"[SpoEntity({Literal(id)}, Table = {Literal(entity.Table.Name)}{schema})]");
        if (entity.Key.KeyGeneration != SpoCatalogKeyGeneration.None)
            source.AppendLine("[SpoDatabaseKey]");
        WriteSystem(source, entity);
        foreach (var index in entity.Indexes)
        {
            var unboundedText = index.Properties.Any(property =>
                property == "Id" && entity.KeyType == "string" ||
                entity.Fields.Any(field => field.Name == property && field.ClrType == "string" && field.Column.MaxLength is null));
            if (unboundedText)
                source.AppendLine("#pragma warning disable SPO0092 // SQLite and PostgreSQL support this existing unbounded text index.");
            var properties = string.Join(", ", index.Properties.Select(static property => $"nameof({property})"));
            var unique = index.Index.IsUnique ? ", Unique = true" : "";
            var condition = index.NotDeleted ? ", Condition = global::Frelis.SPO.Abstractions.Metadata.SpoIndexCondition.NotDeleted" : "";
            source.AppendLine($"[SpoIndex({properties}, Name = {Literal(index.Index.Name)}{unique}{condition})]");
            if (unboundedText)
                source.AppendLine("#pragma warning restore SPO0092");
        }

        var baseClass = "global::Frelis.SPO.Abstractions.Entities." + (entity.System is null ? "SPOLiteObject" : "SPOObject");
        source.AppendLine($"public sealed partial class {entity.Name} : {baseClass}<{entity.KeyType}>");
        source.AppendLine("{");
        foreach (var field in entity.Fields)
        {
            source.AppendLine($"    [SpoField({fields[field.Name].ToString(CultureInfo.InvariantCulture)})]");
            if (field.Name != field.Column.Name)
                source.AppendLine($"    [SpoColumn({Literal(field.Column.Name)})]");

            var nullable = field.Column.IsNullable ? "?" : "";
            if (field.Association is { } association)
            {
                var behavior = association.Unique ? ", Unique = true" : ", Index = false";
                source.AppendLine($"    [SpoAssociation({Literal(association.Name)}{behavior})]");
                source.AppendLine($"    public partial {association.Target.Name}{nullable} {field.Name} {{ get; set; }}");
            }
            else
            {
                if (field.ClrType == "string" && field.Column.MaxLength is { } length)
                    source.AppendLine($"    [SpoMaxLength({Number(length)})]");
                if (field.ClrType == "decimal" && field.Column.Precision is { } precision && field.Column.Scale is { } scale)
                    source.AppendLine($"    [SpoPrecision({Number(precision)}, {Number(scale)})]");
                var initializer = !field.Column.IsNullable && field.ClrType == "string" ? " = string.Empty;"
                    : !field.Column.IsNullable && field.ClrType == "byte[]" ? " = [];" : "";
                source.AppendLine($"    public {field.ClrType}{nullable} {field.Name}");
                source.AppendLine($"    {{ get => field; set => SetPropertyValue(nameof({field.Name}), ref field, value); }}{initializer}");
            }
            source.AppendLine();
        }

        foreach (var inverse in entity.Inverse)
        {
            source.AppendLine($"    [SpoAssociation({Literal(inverse.Name)})]");
            source.AppendLine($"    public partial global::Frelis.SPO.Abstractions.Entities.SpoCollection<{inverse.Source.Name}> {inverse.Collection} {{ get; }}");
            source.AppendLine();
        }

        foreach (var (column, reason) in entity.Omissions)
            source.AppendLine($"    // not mapped: {Comment(column)}. {Comment(reason)}");
        return Finish(source);
    }

    private static void WriteSystem(StringBuilder source, EntityScaffoldPlan entity)
    {
        var mappings = new List<string> { "IdColumn = " + Literal(entity.Key.Name) };
        if (entity.System is not { } system)
        {
            source.AppendLine($"[SpoBaseObject({mappings[0]})]");
            return;
        }

        mappings.Add("CreatedAtColumn = " + Literal(system.Names.CreatedAt));
        mappings.Add("ModifiedAtColumn = " + Literal(system.Names.ModifiedAt));
        if (system.SoftDelete && !system.LegacyDelete)
        {
            mappings.Add("IsDeletedColumn = " + Literal(system.Names.IsDeleted));
            mappings.Add("DeletedAtColumn = " + Literal(system.Names.DeletedAt));
        }
        if (system.Versioning && !system.LegacyLock)
            mappings.Add("VersionColumn = " + Literal(system.Names.Version));
        source.AppendLine($"[SpoBaseObject({string.Join(", ", mappings)})]");

        var legacy = new List<string>();
        if (system.LegacyDelete && system.Names.LegacyDeleteMarker is { } marker)
            legacy.Add("SoftDeleteMarker = " + Literal(marker));
        else
            source.AppendLine(system.SoftDelete ? "[SpoSoftDelete(true)]" : "[SpoSoftDelete(false)]");
        if (system.LegacyLock && system.Names.LegacyLockCounter is { } counter)
            legacy.Add("LockCounter = " + Literal(counter));
        else
            source.AppendLine(system.Versioning ? "[SpoVersioning(true)]" : "[SpoVersioning(false)]");
        if (legacy.Count != 0)
            source.AppendLine($"[SpoLegacyColumns({string.Join(", ", legacy)})]");
    }

    internal static string Module(SpoEntityScaffoldOptions options, IReadOnlyList<EntityScaffoldPlan> entities)
    {
        var source = new StringBuilder();
        source.AppendLine("using System;");
        source.AppendLine("using System.Collections.Generic;");
        source.AppendLine("using Frelis.SPO.Abstractions.Entities;");
        source.AppendLine("using Frelis.SPO.Abstractions.Metadata;");
        source.AppendLine("using Frelis.SPO.Abstractions.Modules;");
        source.AppendLine("using Frelis.SPO.Core.Model;");
        source.AppendLine();
        source.AppendLine($"namespace {options.Namespace};");
        source.AppendLine();
        source.AppendLine($"public sealed class {options.ModuleName} : global::Frelis.SPO.Abstractions.Modules.ISpoModule");
        source.AppendLine("{");
        source.AppendLine("    public global::System.Collections.Generic.IEnumerable<global::Frelis.SPO.Abstractions.Metadata.EntityMetadata> Entities =>");
        source.AppendLine("    [");
        foreach (var entity in entities)
            source.AppendLine($"        {entity.Name}.SpoMetadata,");
        source.AppendLine("    ];");
        source.AppendLine();
        source.AppendLine("    public static global::Frelis.SPO.Core.Model.SpoModelBuilder Configure(global::Frelis.SPO.Core.Model.SpoModelBuilder builder)");
        source.AppendLine("    {");
        source.AppendLine("        global::System.ArgumentNullException.ThrowIfNull(builder);");
        if (entities.Any(static entity => entity.System is not null))
        {
            source.AppendLine("        builder.UseBaseObject(columns =>");
            source.AppendLine("        {");
            source.AppendLine($"            columns.Column(global::Frelis.SPO.Abstractions.Entities.SpoBaseColumn.CreatedBy, {Literal(options.SystemColumns.CreatedBy)});");
            source.AppendLine($"            columns.Column(global::Frelis.SPO.Abstractions.Entities.SpoBaseColumn.ModifiedBy, {Literal(options.SystemColumns.ModifiedBy)});");
            source.AppendLine($"            columns.Column(global::Frelis.SPO.Abstractions.Entities.SpoBaseColumn.DeletedBy, {Literal(options.SystemColumns.DeletedBy)});");
            source.AppendLine("        });");
        }
        source.AppendLine($"        return builder.AddModule<{options.ModuleName}>();");
        source.AppendLine("    }");
        return Finish(source);
    }

    private static string Finish(StringBuilder source) =>
        source.ToString().Replace("\r\n", "\n", StringComparison.Ordinal).TrimEnd() + "\n}\n";

    private static string Number(int value) => value.ToString(CultureInfo.InvariantCulture);

    private static string Literal(string value) => "\"" + JsonEncodedText.Encode(value) + "\"";

    private static string Comment(string text) => string.Concat(text.Select(static character =>
        char.IsControl(character) || character is '\u2028' or '\u2029' ? ' ' : character));
}
