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
using Microsoft.CodeAnalysis.Text;

namespace Frelis.SPO.CodeFixes;

[ExportCodeFixProvider(LanguageNames.CSharp, Name = nameof(NewEntityIdCodeFix)), Shared]
internal sealed class NewEntityIdCodeFix : CodeFixProvider
{
    private const string EntityAttributeName = "Frelis.SPO.Abstractions.Metadata.SpoEntityAttribute";
    private const string RegistryFileName = "spo-ids.json";

    public NewEntityIdCodeFix() { }

    public override ImmutableArray<string> FixableDiagnosticIds { get; } = ["SPO0002", "SPO0003", "SPO0043", "CS7036"];

    public override FixAllProvider? GetFixAllProvider() => null;

    public override async Task RegisterCodeFixesAsync(CodeFixContext context)
    {
        var document = context.Document;
        var ct = context.CancellationToken;
        var root = await document.GetSyntaxRootAsync(ct).ConfigureAwait(false);
        var model = await document.GetSemanticModelAsync(ct).ConfigureAwait(false);
        var declaration = root?.FindToken(context.Span.Start).Parent?.FirstAncestorOrSelf<ClassDeclarationSyntax>();
        if (root is null || model is null || declaration is null
            || model.GetDeclaredSymbol(declaration, ct) is not { } entity)
            return;

        var attribute = declaration.AttributeLists.SelectMany(static list => list.Attributes).FirstOrDefault(candidate =>
            model.GetTypeInfo(candidate, ct).Type?.ToDisplayString() == EntityAttributeName);
        if (attribute is null || (context.Diagnostics.All(static diagnostic => diagnostic.Id == "CS7036")
            && (!attribute.Span.IntersectsWith(context.Span) || IdArgument(attribute) is not null)))
            return;

        var registries = document.Project.AdditionalDocuments.Where(static additional => additional.Name == RegistryFileName).ToArray();
        if (registries.Length > 1)
            return;

        IdRegistry? registry = null;
        SourceText? registryText = null;
        var registryDocument = registries.SingleOrDefault();
        if (registryDocument is not null)
        {
            registryText = await registryDocument.GetTextAsync(ct).ConfigureAwait(false);
            registry = IdRegistryReader.Read(registryText.ToString()).Registry;
            if (registry is null)
                return; // Assign the ID and update its registry as one action.
        }

        var idArgument = IdArgument(attribute);
        var oldId = idArgument is not null && model.GetConstantValue(idArgument.Expression, ct) is { HasValue: true, Value: string text }
            && Guid.TryParse(text, out var parsed) ? (Guid?)parsed : null;
        var typeName = entity.ToDisplayString(SymbolDisplayFormat.CSharpErrorMessageFormat);
        var assembly = entity.ContainingAssembly.Name;
        var solution = document.Project.Solution;
        var title = CodeFixMessages.Get("NewEntityId");
        context.RegisterCodeFix(CodeAction.Create(title, _ =>
        {
            var now = DateTimeOffset.UtcNow;
            Guid assigned;
            do
            {
                assigned = Guid7.New(now);
            }
            while (registry?.Records.Items.OfType<EntityIdRecord>().Any(entry => Guid.TryParse(entry.Id, out var known) && known == assigned) == true);

            var id = assigned.ToString("D");
            var updated = UpdateAttribute(attribute, idArgument, id);
            var changed = document.WithSyntaxRoot(root.ReplaceNode(attribute, updated)).Project.Solution;
            if (registry is not null && registryDocument is not null && registryText is not null)
            {
                var records = registry.Records.Items.Select(record =>
                    record is EntityIdRecord entry && entry.Status == IdRecordStatus.Active
                        && entry.Class == typeName && entry.Assembly == assembly
                        && Guid.TryParse(entry.Id, out var existing) && existing == oldId
                        ? entry with { Status = IdRecordStatus.Retired }
                        : record).ToList();
                records.Add(new EntityIdRecord(id, typeName, assembly, IdRecordStatus.Active, now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)));
                var replacement = SourceText.From(IdRegistryWriter.Write(records), registryText.Encoding);
                foreach (var project in solution.Projects)
                    foreach (var additional in project.AdditionalDocuments)
                        if (additional.Id == registryDocument.Id || (registryDocument.FilePath is { } path && additional.FilePath == path))
                            changed = changed.WithAdditionalDocumentText(additional.Id, replacement);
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
