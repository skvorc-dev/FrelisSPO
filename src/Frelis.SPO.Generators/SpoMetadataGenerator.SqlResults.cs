using System.Collections.Immutable;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Frelis.SPO.Generators;

// Card P1.F21.2 (D-136): a typed reader for each [SpoSqlResult] type, no reflection. The type registers itself from a module initializer.
public sealed partial class SpoMetadataGenerator
{
    private const string SqlResultAttribute = "Frelis.SPO.Abstractions.Metadata.SpoSqlResultAttribute";
    internal const string SqlResultTrackingName = "SpoSqlResults";

    private static void InitializeSqlResults(IncrementalGeneratorInitializationContext context)
    {
        var results = context.SyntaxProvider
            .ForAttributeWithMetadataName(
                SqlResultAttribute,
                static (node, _) => node is TypeDeclarationSyntax,
                static (ctx, ct) => AnalyzeSqlResult(ctx, ct))
            .WithTrackingName(SqlResultTrackingName);
        context.RegisterSourceOutput(results, static (spc, model) => EmitSqlResult(spc, model));
    }

    private static SqlResultModel AnalyzeSqlResult(GeneratorAttributeSyntaxContext ctx, CancellationToken ct)
    {
        _ = ct;
        var symbol = (INamedTypeSymbol)ctx.TargetSymbol;
        var declaration = (TypeDeclarationSyntax)ctx.TargetNode;
        var name = symbol.ToDisplayString();
        var location = LocationInfo.From(declaration.Identifier.GetLocation());
        var diagnostics = new List<DiagnosticInfo>();
        var empty = new SqlResultModel(name, string.Empty, string.Empty, false, default, false, new EquatableArray<DiagnosticInfo>(ImmutableArray<DiagnosticInfo>.Empty));
        DiagnosticInfo Report(DiagnosticDescriptor descriptor, params string[] args) => new(descriptor, location, Args(args));

        if (symbol.TypeKind != TypeKind.Class || symbol.ContainingType is not null || symbol.IsGenericType || symbol.IsAbstract || symbol.IsStatic
            || !declaration.Modifiers.Any(SyntaxKind.PartialKeyword))
        {
            diagnostics.Add(Report(Diagnostics.SqlResultShape, name));
            return empty with { Diagnostics = new(diagnostics.ToImmutableArray()) };
        }

        var constructors = symbol.InstanceConstructors.Where(static c => c.DeclaredAccessibility == Accessibility.Public && !c.IsImplicitlyDeclared || c is { IsImplicitlyDeclared: true, Parameters.Length: 0 }).ToArray();
        var withParameters = constructors.Where(static c => c.Parameters.Length > 0 && !IsCopyConstructor(c)).ToArray();
        var members = new List<SqlResultMember>();
        bool byConstructor;
        if (withParameters.Length == 1)
        {
            byConstructor = true;
            foreach (var parameter in withParameters[0].Parameters)
                members.Add(Member(parameter.Name, parameter.Type, parameter.NullableAnnotation, name, diagnostics, location));
        }
        else if (withParameters.Length == 0 && constructors.Any(static c => c.Parameters.Length == 0))
        {
            byConstructor = false;
            foreach (var property in symbol.GetMembers().OfType<IPropertySymbol>()
                         .Where(static p => p is { DeclaredAccessibility: Accessibility.Public, IsStatic: false, IsIndexer: false, SetMethod: { DeclaredAccessibility: Accessibility.Public } })
                         .OrderBy(static p => p.Locations.FirstOrDefault()?.SourceSpan.Start ?? 0))
                members.Add(Member(property.Name, property.Type, property.NullableAnnotation, name, diagnostics, location));
        }
        else
        {
            diagnostics.Add(Report(Diagnostics.SqlResultConstructor, name));
            return empty with { Diagnostics = new(diagnostics.ToImmutableArray()) };
        }

        if (members.Count == 0 && diagnostics.Count == 0)
            diagnostics.Add(Report(Diagnostics.SqlResultConstructor, name));
        var ns = symbol.ContainingNamespace.IsGlobalNamespace ? string.Empty : symbol.ContainingNamespace.ToDisplayString();
        var keyword = symbol.IsRecord ? "record" : "class";
        return new SqlResultModel(name, ns, symbol.Name, symbol.IsRecord, new EquatableArray<SqlResultMember>(members.ToImmutableArray()), byConstructor,
            new EquatableArray<DiagnosticInfo>(diagnostics.ToImmutableArray())) with { Keyword = keyword };
    }

    private static bool IsCopyConstructor(IMethodSymbol constructor) =>
        constructor.Parameters.Length == 1 && SymbolEqualityComparer.Default.Equals(constructor.Parameters[0].Type, constructor.ContainingType);

    private static SqlResultMember Member(string name, ITypeSymbol type, NullableAnnotation annotation, string owner, List<DiagnosticInfo> diagnostics, LocationInfo location)
    {
        var underlying = type is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } nullable ? nullable.TypeArguments[0] : type;
        var isNullable = !ReferenceEquals(underlying, type) || (type.IsReferenceType && annotation == NullableAnnotation.Annotated);
        var display = underlying.WithNullableAnnotation(NullableAnnotation.None).ToDisplayString();
        if (!SqlResultScalars.Contains(display))
            diagnostics.Add(new DiagnosticInfo(Diagnostics.SqlResultMemberType, location, Args(owner, name, display)));
        return new SqlResultMember(name, display, isNullable, underlying.IsValueType);
    }

    private static readonly HashSet<string> SqlResultScalars =
    [
        "bool", "int", "long", "double", "decimal", "string", "System.Guid", "System.DateTime", "System.DateTimeOffset", "System.DateOnly", "System.TimeOnly", "byte[]",
    ];

    private static string Global(string type) => type.StartsWith("System.", StringComparison.Ordinal) ? "global::" + type : type;

    private static void EmitSqlResult(SourceProductionContext spc, SqlResultModel model)
    {
        foreach (var diagnostic in model.Diagnostics.Items)
            spc.ReportDiagnostic(diagnostic.ToDiagnostic());
        if (model.Diagnostics.Items.Length > 0)
            return;

        var members = model.Members.Items;
        var sb = new StringBuilder("// <auto-generated/>\n#nullable enable\n");
        var indent = string.Empty;
        if (model.Namespace.Length > 0)
        {
            sb.Append("namespace ").Append(model.Namespace).Append("\n{\n");
            indent = "    ";
        }
        sb.Append(indent).Append("partial ").Append(model.Keyword).Append(' ').Append(model.Name).Append('\n').Append(indent).Append("{\n");
        sb.Append(indent).Append("    [global::System.Runtime.CompilerServices.ModuleInitializer]\n");
        sb.Append(indent).Append("    internal static void SpoRegisterSqlResult() =>\n");
        sb.Append(indent).Append("        global::Frelis.SPO.Abstractions.Query.SpoSqlResults.Register(new global::Frelis.SPO.Abstractions.Query.SpoSqlResultShape<")
            .Append(model.Name).Append(">(\n");
        sb.Append(indent).Append("            [");
        sb.Append(string.Join(", ", members.Select(m => $"new(\"{m.Name}\", typeof({Global(m.Type)}), {(m.IsNullable ? "true" : "false")})")));
        sb.Append("],\n");
        sb.Append(indent).Append("            static v => new ").Append(model.Name);
        string Cast(SqlResultMember m, int i)
        {
            var type = Global(m.Type) + (m.IsNullable ? "?" : string.Empty);
            return m.IsNullable ? $"({type})v[{i}]" : $"({type})v[{i}]!";
        }
        if (model.ByConstructor)
            sb.Append('(').Append(string.Join(", ", members.Select((m, i) => Cast(m, i)))).Append("))");
        else
            sb.Append(" { ").Append(string.Join(", ", members.Select((m, i) => m.Name + " = " + Cast(m, i)))).Append(" })");
        sb.Append(");\n").Append(indent).Append("}\n");
        if (model.Namespace.Length > 0)
            sb.Append("}\n");
        var hint = new StringBuilder();
        foreach (var ch in model.FullName)
            hint.Append(char.IsLetterOrDigit(ch) ? ch : '_');
        spc.AddSource(hint + "_" + StableHash(model.FullName) + ".SpoSqlResult.g.cs", sb.ToString());
    }
}

internal sealed record SqlResultMember(string Name, string Type, bool IsNullable, bool IsValueType);

internal sealed record SqlResultModel(
    string FullName, string Namespace, string Name, bool IsRecord, EquatableArray<SqlResultMember> Members, bool ByConstructor, EquatableArray<DiagnosticInfo> Diagnostics)
{
    public string Keyword { get; init; } = "class";
}
