using System.Collections.Immutable;
using System.Globalization;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Frelis.SPO.Generators.Resources;

namespace Frelis.SPO.Generators;

// MG-04: lists the [SpoMigration] classes of an assembly in generated code, so the registration needs no reflection (D-68).
public sealed partial class SpoMetadataGenerator
{
    private const string MigrationAttribute = "Frelis.SPO.Abstractions.Migrations.SpoMigrationAttribute";
    private const string MigrationBase = "Frelis.SPO.Abstractions.Migrations.SpoMigration";
    internal const string MigrationTrackingName = "SpoMigrations";

    private static MigrationModel AnalyzeMigration(GeneratorAttributeSyntaxContext ctx, CancellationToken ct)
    {
        var symbol = (INamedTypeSymbol)ctx.TargetSymbol;
        var declaration = (TypeDeclarationSyntax)ctx.TargetNode;
        var location = LocationInfo.From(declaration.Identifier.GetLocation());
        var displayName = symbol.ToDisplayString();
        var diagnostics = new List<DiagnosticInfo>();
        var compilation = ctx.SemanticModel.Compilation;

        var derives = false;
        for (var type = symbol.BaseType; type is not null; type = type.BaseType)
            if (type.ToDisplayString() == MigrationBase)
                derives = true;

        if (!derives)
            diagnostics.Add(new(Diagnostics.InvalidMigrationClass, location, Args(displayName, "NotMigration")));
        else if (symbol.IsAbstract || symbol.IsStatic || IsGenericChain(symbol))
            diagnostics.Add(new(Diagnostics.InvalidMigrationClass, location, Args(displayName, "Shape")));
        else if (!compilation.IsSymbolAccessibleWithin(symbol, compilation.Assembly)
                 || !symbol.InstanceConstructors.Any(c => c.Parameters.Length == 0 && compilation.IsSymbolAccessibleWithin(c, compilation.Assembly)))
            diagnostics.Add(new(Diagnostics.InvalidMigrationClass, location, Args(displayName, "Constructor")));

        var attribute = ctx.Attributes[0];
        var attributeLocation = attribute.ApplicationSyntaxReference?.GetSyntax(ct).GetLocation() is { } l ? LocationInfo.From(l) : location;
        var arguments = attribute.ConstructorArguments;
        var stream = arguments.Length > 0 ? arguments[0].Value as string ?? string.Empty : string.Empty;
        var version = arguments.Length > 1 && arguments[1].Value is long v ? v : 0;
        var name = arguments.Length > 2 ? arguments[2].Value as string ?? string.Empty : string.Empty;
        var after = attribute.NamedArguments.FirstOrDefault(a => a.Key == "After").Value.Value as string;
        var allowDataLoss = attribute.NamedArguments.FirstOrDefault(a => a.Key == "AllowDataLoss").Value.Value is true;

        if (string.IsNullOrWhiteSpace(stream))
            diagnostics.Add(new(Diagnostics.InvalidMigrationAttribute, attributeLocation, Args(displayName, "Stream")));
        if (version <= 0)
            diagnostics.Add(new(Diagnostics.InvalidMigrationAttribute, attributeLocation, Args(displayName, "Version")));
        if (string.IsNullOrWhiteSpace(name))
            diagnostics.Add(new(Diagnostics.InvalidMigrationAttribute, attributeLocation, Args(displayName, "Name")));
        if (after is not null && !IsValidAfter(after))
            diagnostics.Add(new(Diagnostics.InvalidMigrationAttribute, attributeLocation, Args(displayName, "After")));

        return new MigrationModel(displayName, symbol.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat), stream, version, name, after,
            allowDataLoss, location, new EquatableArray<DiagnosticInfo>([.. diagnostics]));
    }

    // stream:version with a positive version, split at the last colon (the same rule as SpoMigrationRegistration).
    private static bool IsValidAfter(string after)
    {
        var colon = after.LastIndexOf(':');
        return colon > 0 && long.TryParse(after.Substring(colon + 1), NumberStyles.None, CultureInfo.InvariantCulture, out var version) && version > 0;
    }

    private static void EmitMigrations(SourceProductionContext spc, (ImmutableArray<MigrationModel> Models, string AssemblyName) input)
    {
        var models = input.Models;
        var valid = new List<MigrationModel>();
        foreach (var model in models)
        {
            foreach (var diagnostic in model.Diagnostics.Items)
                spc.ReportDiagnostic(Diagnostic.Create(diagnostic.Descriptor, diagnostic.Location.ToLocation(), diagnostic.Args.Items[0],
                    DiagnosticMessages.Get(diagnostic.Descriptor.Id + "_Reason" + diagnostic.Args.Items[1])));
            if (model.Diagnostics.Items.Length == 0)
                valid.Add(model);
        }

        var duplicated = valid
            .GroupBy(m => (m.Stream, m.Version))
            .Where(g => g.Count() > 1)
            .SelectMany(g => g)
            .ToList();
        foreach (var model in duplicated)
            spc.ReportDiagnostic(Diagnostic.Create(Diagnostics.DuplicateMigrationVersion, model.Location.ToLocation(),
                model.DisplayName, model.Stream, model.Version.ToString(CultureInfo.InvariantCulture)));

        var listed = valid.Except(duplicated).OrderBy(m => m.Stream, StringComparer.Ordinal).ThenBy(m => m.Version).ToList();
        if (listed.Count == 0)
            return;

        var className = new StringBuilder();
        foreach (var ch in input.AssemblyName)
            className.Append(char.IsLetterOrDigit(ch) ? ch : '_');
        if (className.Length == 0 || char.IsDigit(className[0]))
            className.Insert(0, '_');
        className.Append("Migrations");

        const string registration = "global::Frelis.SPO.Abstractions.Migrations.SpoMigrationRegistration";
        var source = new StringBuilder();
        source.AppendLine("// <auto-generated/>");
        source.AppendLine("#nullable enable");
        source.AppendLine("namespace Frelis.SPO.Generated");
        source.AppendLine("{");
        source.AppendLine($"    /// <summary>The migrations of assembly {input.AssemblyName.Replace("&", "&amp;").Replace("<", "&lt;")}, ordered by stream and version; pass the list to <c>SpoModelBuilder.UseMigrations</c>.</summary>");
        source.AppendLine($"    internal static class {className}");
        source.AppendLine("    {");
        source.AppendLine($"        public static global::System.Collections.Generic.IReadOnlyList<{registration}> All {{ get; }} = new {registration}[]");
        source.AppendLine("        {");
        foreach (var m in listed)
            source.AppendLine($"            new {registration}({Literal(m.Stream)}, {m.Version.ToString(CultureInfo.InvariantCulture)}L, {Literal(m.Name)}, new {m.TypeExpression}(), {(m.After is null ? "null" : Literal(m.After))}, {(m.AllowDataLoss ? "true" : "false")}),");
        source.AppendLine("        };");
        source.AppendLine("    }");
        source.AppendLine("}");
        spc.AddSource("SpoMigrations.g.cs", source.ToString());
    }

    private static string Literal(string value) => SymbolDisplay.FormatLiteral(value, quote: true);
}
