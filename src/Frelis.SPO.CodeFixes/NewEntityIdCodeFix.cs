using System.Collections.Immutable;
using System.Composition;
using System.Globalization;
using Frelis.SPO.CodeFixes.Resources;
using Frelis.SPO.Generators.Registry;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeActions;
using Microsoft.CodeAnalysis.CodeFixes;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Formatting;

namespace Frelis.SPO.CodeFixes;

[ExportCodeFixProvider(LanguageNames.CSharp, Name = nameof(NewEntityIdCodeFix)), Shared]
internal sealed class NewEntityIdCodeFix : CodeFixProvider
{
    private const string EntityAttributeName = "Frelis.SPO.Abstractions.Metadata.SpoEntityAttribute";
    private const string ViewAttributeName = "Frelis.SPO.Abstractions.Metadata.SpoViewAttribute";

    public NewEntityIdCodeFix() { }

    public override ImmutableArray<string> FixableDiagnosticIds { get; } = ["SPO0002", "SPO0003", "SPO0043", "SPO0100", "CS7036", "SPO0195"];

    public override FixAllProvider? GetFixAllProvider() => null;

    public override async Task RegisterCodeFixesAsync(CodeFixContext context)
    {
        if (context.Diagnostics.All(static diagnostic => diagnostic.Id == "SPO0195"
            && (!diagnostic.Properties.TryGetValue("id", out var id) || !Guid.TryParse(id, out _))))
            return;

        var document = context.Document;
        var ct = context.CancellationToken;
        var root = await document.GetSyntaxRootAsync(ct).ConfigureAwait(false);
        var model = await document.GetSemanticModelAsync(ct).ConfigureAwait(false);
        var declaration = root?.FindToken(context.Span.Start).Parent?.FirstAncestorOrSelf<ClassDeclarationSyntax>();
        if (root is null || model is null || declaration is null
            || model.GetDeclaredSymbol(declaration, ct) is not { } entity)
            return;

        var attributes = declaration.AttributeLists.SelectMany(static list => list.Attributes)
            .Select(candidate => (Syntax: candidate, Name: model.GetTypeInfo(candidate, ct).Type?.ToDisplayString()))
            .Where(static candidate => candidate.Name is EntityAttributeName or ViewAttributeName).Take(2).ToArray();
        if (attributes.Length != 1)
            return;
        var (attribute, name) = attributes[0];
        if (context.Diagnostics.All(static diagnostic => diagnostic.Id == "CS7036")
            && (!attribute.Span.IntersectsWith(context.Span) || IdArgument(attribute) is not null))
            return;
        var view = name == ViewAttributeName;

        var registries = RegistryEdit.Find(document.Project).ToArray();
        if (registries.Length > 1)
            return;
        var registry = registries.Length == 1 ? await RegistryEdit.ReadAsync(registries[0], ct).ConfigureAwait(false) : null;
        if (registries.Length == 1 && registry is null)
            return; // Assign the ID and update its registry as one action.

        var idArgument = IdArgument(attribute);
        var oldId = idArgument is not null && model.GetConstantValue(idArgument.Expression, ct) is { HasValue: true, Value: string text }
            && Guid.TryParse(text, out var parsed) ? (Guid?)parsed : null;
        var typeName = entity.ToDisplayString(SymbolDisplayFormat.CSharpErrorMessageFormat);
        var assembly = entity.ContainingAssembly.Name;
        // An invalid or missing source ID retires the one active record of the class; several of them are ambiguous, so no action.
        var retiring = view || oldId is not null ? null : registry?.Registry.Records.Items.OfType<EntityIdRecord>()
            .Where(entry => entry.Status == IdRecordStatus.Active && entry.Class == typeName && entry.Assembly == assembly).ToArray();
        if (retiring is { Length: > 1 })
            return;
        var retiringId = retiring is { Length: 1 } ? retiring[0].Id : null;
        var title = CodeFixMessages.Get("NewEntityId");
        context.RegisterCodeFix(CodeAction.Create(title, _ =>
        {
            var now = DateTimeOffset.UtcNow;
            Guid assigned;
            do
            {
                assigned = Guid7.New(now);
            }
            while (registry?.Registry.Records.Items.OfType<EntityIdRecord>().Any(entry => Guid.TryParse(entry.Id, out var known) && known == assigned) == true);

            var id = assigned.ToString("D");
            var updated = UpdateAttribute(attribute, idArgument, id);
            var changed = document.WithSyntaxRoot(root.ReplaceNode(attribute, updated)).Project.Solution;
            // The registry tracks entity and shared base declarations. A view only changes in source.
            if (!view && registry is not null)
            {
                // The repaired class keeps its table: a scaffold of the same table finds the new record. The retired record keeps the
                // binding too, so its name stays reserved; only the active record claims the table.
                EntityIdRecord? mapped = null;
                var records = registry.Registry.Records.Items.Select(record =>
                {
                    if (record is not EntityIdRecord entry || entry.Status != IdRecordStatus.Active
                        || entry.Class != typeName || entry.Assembly != assembly
                        || !(retiringId is not null ? entry.Id == retiringId : Guid.TryParse(entry.Id, out var existing) && existing == oldId))
                        return record;
                    if (entry.TableName is not null)
                        mapped = entry;
                    return entry with { Status = IdRecordStatus.Retired };
                }).ToList();
                records.Add(new EntityIdRecord(id, typeName, assembly, IdRecordStatus.Active, now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                    mapped?.TableSchema, mapped?.TableName));
                changed = registry.Apply(changed, records);
            }
            return Task.FromResult(changed);
        }, nameof(NewEntityIdCodeFix)), context.Diagnostics);
    }

    private static AttributeArgumentSyntax? IdArgument(AttributeSyntax attribute) => attribute.ArgumentList?.Arguments
        .FirstOrDefault(static argument => argument.NameEquals is null && (argument.NameColon is null || argument.NameColon.Name.Identifier.ValueText == "id"));

    private static AttributeSyntax UpdateAttribute(AttributeSyntax attribute, AttributeArgumentSyntax? argument, string id)
    {
        var literal = SyntaxFactory.LiteralExpression(SyntaxKind.StringLiteralExpression, SyntaxFactory.Literal(id));
        if (argument is not null)
            return attribute.ReplaceNode(argument.Expression, literal.WithTriviaFrom(argument.Expression));
        var arguments = attribute.ArgumentList ?? SyntaxFactory.AttributeArgumentList();
        return attribute.WithArgumentList(arguments.WithArguments(arguments.Arguments.Insert(0, SyntaxFactory.AttributeArgument(literal))))
            .WithAdditionalAnnotations(Formatter.Annotation);
    }
}
