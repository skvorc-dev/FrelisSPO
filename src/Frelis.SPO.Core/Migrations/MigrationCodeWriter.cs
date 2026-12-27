using System.Globalization;
using System.Text;
using Frelis.SPO.Abstractions.Migrations;
using Frelis.SPO.Abstractions.Schema;

namespace Frelis.SPO.Core.Migrations;

/// <summary>Writes scaffolded operations as a C# migration class in the authoring form (card P1.F9.4b).</summary>
/// <remarks>
/// The text depends only on the operations and the options, so the same model gives the same class on every run. Every name is written
/// as a C# string literal with its quotes and backslashes escaped; the names come from validated metadata or a validated snapshot anyway.
/// </remarks>
internal static class MigrationCodeWriter
{
    private const string Indent = "        ";

    public static string Write(IReadOnlyList<SpoMigrationOperation> operations, SpoMigrationScaffoldOptions options)
    {
        var losesData = operations.Any(static o => o.LosesData);
        var usesSchema = operations.Any(static o => o.Column is not null || o.Columns.Count > 0 || o.Condition is not null);
        var code = new StringBuilder();
        code.Append("// Scaffolded by FrankenSPO from the model. Review it, then commit it with its snapshot file.\n");
        if (operations.Any(static o => o.Kind is SpoMigrationOperationKind.EnableTenantMode or SpoMigrationOperationKind.MarkCompanyOwned || o.EntityIds.Count > 0))
            code.Append("using System;\n");
        code.Append("using Frelis.SPO.Abstractions.Migrations;\n");
        if (usesSchema)
            code.Append("using Frelis.SPO.Abstractions.Schema;\n");
        code.Append('\n').Append("namespace ").Append(options.Namespace).Append(";\n\n");
        var attribute = $"[SpoMigration({Literal(options.Stream)}, {options.Version.ToString(CultureInfo.InvariantCulture)}, {Literal(options.Name)}";
        if (losesData)
        {
            code.Append("// This migration loses data. Read the steps marked below; when they are what you want, remove the comment around AllowDataLoss.\n");
            code.Append(attribute).Append(" /*, AllowDataLoss = true */)]\n");
        }
        else
            code.Append(attribute).Append(")]\n");
        code.Append("public sealed class ").Append(options.TypeName).Append(" : SpoMigration\n{\n");
        code.Append("    protected override void Up(SpoMigrationBuilder m)\n    {\n");
        foreach (var operation in operations)
            WriteOperation(code, operation);
        code.Append("    }\n}\n");
        return code.ToString();
    }

    private static void WriteOperation(StringBuilder code, SpoMigrationOperation operation)
    {
        // D-135: the table and its schema are written apart.
        var table = Literal(operation.Kind == SpoMigrationOperationKind.Sql ? operation.Table : QualifiedName.Bare(operation.Table));
        var schema = operation.Schema is { } named ? ", schema: " + Literal(named) : string.Empty;
        switch (operation.Kind)
        {
            case SpoMigrationOperationKind.CreateTable:
                code.Append(Indent).Append("m.CreateTable(").Append(table).Append(",\n");
                code.Append(Indent).Append("    [\n");
                foreach (var column in operation.Columns)
                    code.Append(Indent).Append("        ").Append(Column(column)).Append(",\n");
                code.Append(Indent).Append("    ],\n");
                code.Append(Indent).Append("    ").Append(Names(operation.KeyColumns));
                if (operation.ForeignKeys.Count > 0)
                {
                    code.Append(",\n").Append(Indent).Append("    [\n");
                    foreach (var key in operation.ForeignKeys)
                        code.Append(Indent).Append("        ").Append(ForeignKey(key)).Append(",\n");
                    code.Append(Indent).Append("    ]");
                }
                // The unique key ([tenant,] company, key) of a company-owned table, the target of references to it (D-156, card P1.F10.5b).
                if (operation.UniqueKeys.Count > 0)
                    code.Append(",\n").Append(Indent).Append("    uniqueKeys: [").Append(string.Join(", ", operation.UniqueKeys.Select(Names))).Append(']');
                code.Append(schema).Append(");\n");
                break;
            case SpoMigrationOperationKind.DropTable:
                code.Append(Indent).Append("// Loses data: the table and all its rows are dropped.\n");
                code.Append(Indent).Append("m.DropTable(").Append(table).Append(schema).Append(");\n");
                break;
            case SpoMigrationOperationKind.RenameTable:
                code.Append(Indent).Append("m.RenameTable(").Append(table).Append(", ").Append(Literal(operation.NewName!)).Append(schema).Append(");\n");
                break;
            case SpoMigrationOperationKind.AddColumn:
                code.Append(Indent).Append("m.AddColumn(").Append(table).Append(", ").Append(Column(operation.Column!));
                var referencedSchema = string.Empty;
                if (operation.ForeignKeys is [{ Columns.Count: 1 } single])
                {
                    code.Append(", ").Append(Literal(QualifiedName.Bare(single.ReferencedTable))).Append(", ").Append(Literal(single.ReferencedColumns[0]));
                    if (QualifiedName.SchemaOf(single.ReferencedTable) is { } referenced)
                        referencedSchema = ", referencedSchema: " + Literal(referenced);
                }
                else if (operation.ForeignKeys is [var composite])
                    code.Append(", ").Append(ForeignKey(composite));
                code.Append(schema).Append(referencedSchema).Append(");\n");
                break;
            case SpoMigrationOperationKind.DropColumn:
                code.Append(Indent).Append("// Loses data: the column and its values are dropped.\n");
                code.Append(Indent).Append("m.DropColumn(").Append(table).Append(", ").Append(Literal(operation.Name!)).Append(schema).Append(");\n");
                break;
            case SpoMigrationOperationKind.RenameColumn:
                code.Append(Indent).Append("m.RenameColumn(").Append(table).Append(", ").Append(Literal(operation.Name!)).Append(", ")
                    .Append(Literal(operation.NewName!)).Append(schema).Append(");\n");
                break;
            case SpoMigrationOperationKind.ChangeMaxLength:
                code.Append(Indent).Append("m.ChangeMaxLength(").Append(table).Append(", ").Append(Column(operation.Column!)).Append(", previousMaxLength: ")
                    .Append(operation.PreviousMaxLength is { } before ? before.ToString(CultureInfo.InvariantCulture) : "null").Append(schema).Append(");\n");
                break;
            case SpoMigrationOperationKind.ChangeGeneratedKey:
                code.Append(Indent).Append("m.ChangeGeneratedKey(").Append(table).Append(", ").Append(Column(operation.Column!)).Append(schema).Append(");\n");
                break;
            case SpoMigrationOperationKind.ChangeColumnDefault:
                code.Append(Indent).Append("m.ChangeColumnDefault(").Append(table).Append(", ").Append(Column(operation.Column!)).Append(schema).Append(");\n");
                break;
            case SpoMigrationOperationKind.MakeNullable:
                code.Append(Indent).Append("m.MakeNullable(").Append(table).Append(", ").Append(Column(operation.Column!)).Append(schema).Append(");\n");
                break;
            case SpoMigrationOperationKind.CreateIndex:
            case SpoMigrationOperationKind.CreateUniqueIndex:
                code.Append(Indent).Append(operation.Kind == SpoMigrationOperationKind.CreateIndex ? "m.CreateIndex(" : "m.CreateUniqueIndex(")
                    .Append(table).Append(", ").Append(Literal(operation.Name!)).Append(", ").Append(Names(operation.KeyColumns));
                if (operation.Condition is { } condition)
                    code.Append(", ").Append(Condition(condition));
                code.Append(schema).Append(");\n");
                break;
            case SpoMigrationOperationKind.DropIndex:
                code.Append(Indent).Append("m.DropIndex(").Append(table).Append(", ").Append(Literal(operation.Name!)).Append(schema).Append(");\n");
                break;
            case SpoMigrationOperationKind.CreateView:
                code.Append(Indent).Append("m.CreateView(").Append(table).Append(", ").Append(Literal(operation.Sql!)).Append(");\n");
                break;
            case SpoMigrationOperationKind.DropView:
                code.Append(Indent).Append("m.DropView(").Append(table).Append(");\n");
                break;
            case SpoMigrationOperationKind.EnableTenantMode:
                // D-88: the scaffolder cannot know which tenant owns the rows that are there. The #error keeps the class from compiling
                // until the developer writes it; Guid.Empty is refused by the builder as well, so a deleted line alone fails at run time.
                code.Append("#error Fill in the tenant that owns the existing rows in existingRows, then delete this line.\n");
                code.Append(Indent).Append("m.EnableTenantMode(existingRows: Guid.Empty, ").Append(Literal(operation.Name!)).Append(", ")
                    .Append(Names(operation.Tables)).Append(");\n");
                break;
            case SpoMigrationOperationKind.DisableTenantMode:
                code.Append(Indent).Append("// Loses data: the tenant column is dropped. Refused while a table holds rows of more than one tenant.\n");
                code.Append(Indent).Append("m.DisableTenantMode(").Append(Literal(operation.Name!)).Append(", ").Append(Names(operation.Tables)).Append(");\n");
                break;
            case SpoMigrationOperationKind.MarkCompanyOwned:
                // D-159: as for the tenant, the scaffolder cannot know which company owns the rows that are there.
                code.Append("#error Fill in the company that owns the existing rows in existingRowsCompany, then delete this line.\n");
                code.Append(Indent).Append("m.MarkCompanyOwned(existingRowsCompany: Guid.Empty, ").Append(Literal(operation.Name!)).Append(", ")
                    .Append(Names(operation.Tables)).Append(", ").Append(Names(operation.Links)).Append(", ").Append(Ids(operation.EntityIds)).Append(");\n");
                break;
            case SpoMigrationOperationKind.UnmarkCompanyOwned:
                code.Append(Indent).Append("// Loses data: the company column is dropped. Refused when a unique index would hold the same values twice.\n");
                code.Append(Indent).Append("m.UnmarkCompanyOwned(").Append(Literal(operation.Name!)).Append(", ").Append(Names(operation.Tables)).Append(", ")
                    .Append(Names(operation.Links)).Append(", ").Append(Ids(operation.EntityIds)).Append(");\n");
                break;
            case SpoMigrationOperationKind.EnableCompanyMode:
                code.Append(Indent).Append("m.EnableCompanyMode(").Append(Literal(operation.Name!)).Append(");\n");
                break;
            case SpoMigrationOperationKind.DisableCompanyMode:
                code.Append(Indent).Append("// Loses data: the company column of the counter table is dropped. Refused while a counter has a company.\n");
                code.Append(Indent).Append("m.DisableCompanyMode(").Append(Literal(operation.Name!)).Append(");\n");
                break;
            default:
                throw new InvalidOperationException("The scaffolder does not write this operation.");
        }
    }

    private static string ForeignKey(SpoMigrationForeignKey key) =>
        "new SpoMigrationForeignKey(" + Names(key.Columns) + ", " + Literal(QualifiedName.Bare(key.ReferencedTable)) + ", " + Names(key.ReferencedColumns) + ")"
        + (QualifiedName.SchemaOf(key.ReferencedTable) is { } schema ? " { ReferencedSchema = " + Literal(schema) + " }" : string.Empty);

    private static string Column(SpoMigrationColumn column)
    {
        var text = new StringBuilder("new SpoMigrationColumn(").Append(Literal(column.Name)).Append(", SpoStorageType.").Append(column.StorageType)
            .Append(", ").Append(column.IsNullable ? "true" : "false").Append(')');
        var init = new List<string>();
        if (column.IsGenerated)
            init.Add("IsGenerated = true");
        if (column.Format is { } format)
            init.Add("Format = " + Literal(format));
        if (column.Precision is { } precision)
            init.Add("Precision = " + precision.ToString(CultureInfo.InvariantCulture));
        if (column.Scale is { } scale)
            init.Add("Scale = " + scale.ToString(CultureInfo.InvariantCulture));
        if (column.MaxLength is { } length)
            init.Add("MaxLength = " + length.ToString(CultureInfo.InvariantCulture));
        if (column.Collation is { } collation)
            init.Add("Collation = " + Literal(collation));
        if (column.CollationIgnoresCase)
            init.Add("CollationIgnoresCase = true");
        if (column.ColumnDefault is { } declared)
        {
            static string Optional(string? expression) => expression is null ? "null" : Literal(expression);
            init.Add($"ColumnDefault = new Frelis.SPO.Abstractions.Metadata.SpoColumnDefaultExpressions({Optional(declared.Sqlite)}, {Optional(declared.PostgreSql)}, {Optional(declared.SqlServer)})");
        }
        // The scaffolder never knows a value; the placeholder does not compile, so the developer has to write one.
        if (column.DefaultValue is SpoMigrationDefaultPlaceholder)
            init.Add("DefaultValue = " + SpoMigrationDefaultPlaceholder.Text);
        else if (column.DefaultValue is Guid guid)
            init.Add("DefaultValue = new Guid(\"" + guid.ToString("D") + "\")");
        if (init.Count > 0)
            text.Append(" { ").Append(string.Join(", ", init)).Append(" }");
        return text.ToString();
    }

    private static string Condition(SchemaIndexCondition condition) =>
        "new SchemaIndexCondition([" + string.Join(", ", condition.Terms.Select(static term =>
            "new SchemaIndexTerm(" + Literal(term.Column) + ", SchemaIndexOperator." + term.Operator + term.Value switch
            {
                null => string.Empty,
                bool b => b ? ", true" : ", false",
                long l => ", " + l.ToString(CultureInfo.InvariantCulture) + "L",
                _ => throw new InvalidOperationException("An index condition holds a bool, a long or nothing."),
            } + ")")) + "])";

    private static string Ids(IEnumerable<Guid> ids) => "[" + string.Join(", ", ids.Select(static id => "new Guid(\"" + id.ToString("D") + "\")")) + "]";

    private static string Names(IEnumerable<string> names) => "[" + string.Join(", ", names.Select(Literal)) + "]";

    internal static string Literal(string value)
    {
        var text = new StringBuilder("\"");
        foreach (var c in value)
        {
            switch (c)
            {
                case '"': text.Append("\\\""); break;
                case '\\': text.Append("\\\\"); break;
                default:
                    if (char.IsControl(c) || c > '~')
                        text.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                    else
                        text.Append(c);
                    break;
            }
        }
        return text.Append('"').ToString();
    }
}
