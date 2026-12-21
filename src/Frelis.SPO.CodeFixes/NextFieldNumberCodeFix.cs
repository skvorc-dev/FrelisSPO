using System.Collections.Immutable;
using System.Composition;
using System.Globalization;
using Frelis.SPO.CodeFixes.Resources;
using Frelis.SPO.Generators;
using Frelis.SPO.Generators.Registry;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeActions;
using Microsoft.CodeAnalysis.CodeFixes;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace Frelis.SPO.CodeFixes;

[ExportCodeFixProvider(LanguageNames.CSharp, Name = nameof(NextFieldNumberCodeFix)), Shared]
internal sealed class NextFieldNumberCodeFix : CodeFixProvider
{
    public NextFieldNumberCodeFix() { }

    public override ImmutableArray<string> FixableDiagnosticIds { get; } = ["CS7036", "SPO0004", "SPO0011", "SPO0052", "SPO0080", "SPO0085", "SPO0087", "SPO0195"];

    public override FixAllProvider GetFixAllProvider() => FieldNumberFixAllProvider.Instance;

    public override async Task RegisterCodeFixesAsync(CodeFixContext context)
    {
        if (context.Diagnostics.FirstOrDefault(static diagnostic => diagnostic.Id == "SPO0087"
            && diagnostic.Properties.ContainsKey("valueMemberNumber")) is { } member)
            await RegisterValueMemberFixAsync(context, member).ConfigureAwait(false);

        var edits = new List<FieldNumberSite>();
        foreach (var diagnostic in context.Diagnostics)
            if (await FindSiteAsync(context.Document.Project, diagnostic, context.CancellationToken).ConfigureAwait(false) is { } site)
                edits.Add(site);
        if (edits.Count == 0)
            return;

        var registry = RegistryEdit.Find(context.Document.Project).Take(2).ToArray();
        if (registry.Length > 1 || (registry.Length == 1 && await RegistryEdit.ReadAsync(registry[0], context.CancellationToken).ConfigureAwait(false) is null))
            return;
        context.RegisterCodeFix(CodeAction.Create(CodeFixMessages.Get("NextFieldNumber"),
            ct => ApplyAsync(context.Document.Project.Solution, edits, ct), nameof(NextFieldNumberCodeFix)), context.Diagnostics);
    }

    private static async Task RegisterValueMemberFixAsync(CodeFixContext context, Diagnostic diagnostic)
    {
        var document = context.Document;
        var cancellation = context.CancellationToken;
        if (!int.TryParse(diagnostic.Properties["valueMemberNumber"], NumberStyles.None, CultureInfo.InvariantCulture, out var number)
            || await document.GetSyntaxRootAsync(cancellation).ConfigureAwait(false) is not { } root
            || await document.GetSemanticModelAsync(cancellation).ConfigureAwait(false) is not { } model)
            return;

        var declaration = root.FindToken(diagnostic.Location.SourceSpan.Start).Parent?.AncestorsAndSelf()
            .FirstOrDefault(static node => node is ParameterSyntax or PropertyDeclarationSyntax);
        var lists = declaration switch
        {
            ParameterSyntax parameter => parameter.AttributeLists,
            PropertyDeclarationSyntax property => property.AttributeLists,
            _ => default,
        };
        var attribute = lists.SelectMany(static list => list.Attributes).FirstOrDefault(candidate =>
            model.GetTypeInfo(candidate, cancellation).Type?.ToDisplayString() == SpoMetadataGenerator.FieldAttribute);
        if (attribute is null || NumberArgument(attribute) is null)
            return;
        var updated = ChangeNumber(attribute, number);
        context.RegisterCodeFix(CodeAction.Create(CodeFixMessages.Get("NextFieldNumber"),
            _ => Task.FromResult(document.WithSyntaxRoot(root.ReplaceNode(attribute, updated))), nameof(NextFieldNumberCodeFix)), diagnostic);
    }

    internal static async Task<FieldNumberSite?> FindSiteAsync(Project project, Diagnostic diagnostic, CancellationToken ct)
    {
        if (diagnostic.Id == "SPO0087")
            return null;
        var location = diagnostic.Location;
        if (diagnostic.Id == "SPO0195")
        {
            if (!diagnostic.Properties.TryGetValue("kind", out var kind) || kind != "field" || diagnostic.AdditionalLocations.Count != 1)
                return null;
            location = diagnostic.AdditionalLocations[0];
        }
        var path = location.GetLineSpan().Path;
        var document = location.SourceTree is { } tree ? project.GetDocument(tree)
            : project.Documents.FirstOrDefault(candidate => candidate.FilePath == path);
        if (document is null)
            return null;
        var site = await FindSiteAsync(document, location.SourceSpan, diagnostic.Id == "CS7036", diagnostic.Id == "SPO0052", ct).ConfigureAwait(false);
        if (site is { AddAttribute: true, Path: { } file })
            foreach (var id in project.Solution.GetDocumentIdsWithFilePath(file))
                if (id != document.Id && project.Solution.GetDocument(id) is { } linked
                    && await HasActiveAttributeListAsync(linked, site.Span, ct).ConfigureAwait(false)
                    && await FindSiteAsync(linked, site.Span, missingNumber: false, addAttribute: true, ct).ConfigureAwait(false) is null)
                    return null;
        return site;
    }

    private static async Task<bool> HasActiveAttributeListAsync(Document document, TextSpan span, CancellationToken ct) =>
        await document.GetSyntaxRootAsync(ct).ConfigureAwait(false) is { } root && root.FullSpan.Contains(span)
        && root.FindNode(span, getInnermostNodeForTie: true) is AttributeListSyntax list && list.Span == span;

    private static async Task<FieldNumberSite?> FindSiteAsync(Document document, TextSpan span, bool missingNumber, bool addAttribute, CancellationToken ct)
    {
        if (await document.GetSyntaxRootAsync(ct).ConfigureAwait(false) is not { } root
            || await document.GetSemanticModelAsync(ct).ConfigureAwait(false) is not { } model || !root.FullSpan.Contains(span))
            return null;
        var declaration = root.FindToken(span.Start).Parent?.FirstAncestorOrSelf<PropertyDeclarationSyntax>();
        if (declaration is null || model.GetDeclaredSymbol(declaration, ct) is not IPropertySymbol { IsStatic: false } property
            || !SpoMetadataGenerator.IsPersistentParent(property.ContainingType))
            return null;
        var attribute = declaration.AttributeLists.SelectMany(static list => list.Attributes).FirstOrDefault(candidate =>
            model.GetTypeInfo(candidate, ct).Type?.ToDisplayString() == SpoMetadataGenerator.FieldAttribute);
        if (addAttribute)
        {
            var association = declaration.AttributeLists.FirstOrDefault(list => list.Attributes.Any(candidate =>
                model.GetTypeInfo(candidate, ct).Type?.ToDisplayString() == "Frelis.SPO.Abstractions.Metadata.SpoAssociationAttribute"));
            return attribute is null && association is not null
                ? new(document.Id, document.FilePath, association.Span, property, AddAttribute: true) : null;
        }
        if (attribute is null || (missingNumber && (!attribute.Span.IntersectsWith(span) || NumberArgument(attribute) is not null)))
            return null;
        return new(document.Id, document.FilePath, attribute.Span, property, AddAttribute: false);
    }

    internal static async Task<Solution> ApplyAsync(Solution solution, IReadOnlyList<FieldNumberSite> sites, CancellationToken ct)
    {
        var allocations = new List<(FieldNumberSite Site, int Number, ImmutableArray<DocumentId> Links)>();
        var existing = await PersistentTypesAsync(solution, ct).ConfigureAwait(false);
        var assigned = new HashSet<int>();
        var registries = new Dictionary<DocumentId, RegistryChange>();
        var date = DateTimeOffset.UtcNow.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var groups = sites.GroupBy(static site => (site.Path, Separate: site.Path is null ? site.Document : null, site.Span));
        foreach (var group in groups.OrderBy(static group => group.Key.Path, StringComparer.Ordinal)
            .ThenBy(group => solution.GetProject(group.First().Document.ProjectId)?.AssemblyName, StringComparer.Ordinal)
            .ThenBy(static group => group.Key.Span.Start))
        {
            ct.ThrowIfCancellationRequested();
            var site = group.First();
            if (solution.GetDocument(site.Document) is not { } primary)
                return solution;
            var links = site.Path is { } path ? solution.GetDocumentIdsWithFilePath(path) : [site.Document];
            var original = await primary.GetTextAsync(ct).ConfigureAwait(false);
            var targets = new List<PreparedSite>();
            var unavailable = new HashSet<int>(assigned);
            foreach (var id in links)
            {
                if (solution.GetDocument(id) is not { } document || !original.ContentEquals(await document.GetTextAsync(ct).ConfigureAwait(false)))
                    return solution;
                var linked = id == site.Document ? site : await FindSiteAsync(document, site.Span, missingNumber: false, site.AddAttribute, ct).ConfigureAwait(false);
                if (linked is null || linked.Span != site.Span)
                {
                    // A conditional field attribute can already exist in another linked project. Do not insert a second one there.
                    if (site.AddAttribute && await HasActiveAttributeListAsync(document, site.Span, ct).ConfigureAwait(false))
                        return solution;
                    continue; // The declaration is inactive in this project.
                }
                var target = await PrepareSiteAsync(document.Project, linked, existing, registries, ct).ConfigureAwait(false);
                if (target is null)
                    return solution;
                targets.Add(target);
                unavailable.UnionWith(target.Numbers);
            }
            if (targets.Count == 0)
                return solution;
            var minimum = targets.Max(static target => target.Minimum);
            if (FieldNumberScope.Next(minimum, unavailable) is not { } number || !targets.All(target => RecordField(target, number, date)))
                return solution;
            assigned.Add(number);
            allocations.Add((site, number, links));
        }

        var changed = solution;
        foreach (var group in allocations.GroupBy(static allocation => allocation.Site.Path is null ? allocation.Site.Document : allocation.Links[0]))
        {
            var first = group.First();
            if (solution.GetDocument(first.Site.Document) is not { } primary)
                return solution;
            var text = await primary.GetTextAsync(ct).ConfigureAwait(false);
            var replacements = new List<TextChange>();
            foreach (var (site, number, _) in group)
            {
                if (site.AddAttribute)
                {
                    var argument = number.ToString(CultureInfo.InvariantCulture);
                    replacements.Add(new(new TextSpan(site.Span.Start, 0), $"[global::{SpoMetadataGenerator.FieldAttribute}({argument})] "));
                    continue;
                }
                if (solution.GetDocument(site.Document) is not { } source || await source.GetSyntaxRootAsync(ct).ConfigureAwait(false) is not { } root
                    || root.FindNode(site.Span, getInnermostNodeForTie: true).FirstAncestorOrSelf<AttributeSyntax>() is not { } attribute
                    || attribute.Span != site.Span)
                    return solution;
                replacements.Add(new(site.Span, ChangeNumber(attribute, number).ToString()));
            }
            var updated = text.WithChanges(replacements);
            foreach (var documentId in first.Links)
                changed = changed.WithDocumentText(documentId, updated);
        }
        foreach (var change in registries.Values.Distinct())
            changed = change.Edit.Apply(changed, change.Records);
        return changed;
    }

    private static async Task<PreparedSite?> PrepareSiteAsync(Project project, FieldNumberSite site, IReadOnlyList<INamedTypeSymbol> existing,
        Dictionary<DocumentId, RegistryChange> registries, CancellationToken ct)
    {
        var documents = RegistryEdit.Find(project).Take(2).ToArray();
        if (documents.Length > 1)
            return null;
        RegistryChange? change = null;
        if (documents.Length == 1 && !registries.TryGetValue(documents[0].Id, out change))
        {
            if (await RegistryEdit.ReadAsync(documents[0], ct).ConfigureAwait(false) is not { } edit)
                return null;
            change = new(edit, edit.Registry.Records.Items.ToList());
            foreach (var documentId in edit.Documents)
                registries.Add(documentId, change);
        }

        var owner = site.Property.ContainingType;
        var compilation = await project.GetCompilationAsync(ct).ConfigureAwait(false);
        var types = compilation is null ? existing : existing.Concat(FieldNumberScope.KnownTypes(compilation, owner, ct));
        var scope = FieldNumberScope.Of(site.Property, types, change?.Records ?? []);
        var declaration = change is null ? null : SpoMetadataGenerator.DescribeRegistryDeclaration(owner, ct);
        // The registry needs an identity for the field's owner.
        return change is not null && declaration?.Id is null ? null
            : new(site.Property, change, declaration, scope.Minimum, scope.Numbers, scope.LiveOthers);
    }

    private static bool RecordField(PreparedSite target, int number, string date)
    {
        if (target.Registry is not { } change || target.Declaration is not { Id: { } id } declaration)
            return true;
        var ownerAssembly = target.Property.ContainingAssembly.Name;
        var matchingIds = change.Records.OfType<EntityIdRecord>().Where(entity => FieldNumberScope.SameId(entity.Id, id)).ToArray();
        if (matchingIds.Length == 0)
            change.Records.Add(new EntityIdRecord(id, declaration.Name, ownerAssembly, IdRecordStatus.Active, date));
        else if (!matchingIds.Any(entity => entity.Assembly == ownerAssembly && entity.Status == IdRecordStatus.Active))
            return false;

        for (var index = 0; index < change.Records.Count; index++)
            if (change.Records[index] is FieldIdRecord { Status: IdRecordStatus.Active } previous
                && previous.Owner == declaration.Name && previous.Name == target.Property.Name && previous.Number != number
                && !target.LiveOthers.Contains(previous.Number))
                change.Records[index] = previous with { Status = IdRecordStatus.Retired, RetiredOn = date };
        var entry = new FieldIdRecord(declaration.Name, declaration.Root, number, target.Property.Name, IdRecordStatus.Active, null, declaration.RootAssembly);
        // The same record of an older file (no root assembly) is attributed in place rather than written twice.
        var older = change.Records.IndexOf(entry with { RootAssembly = null });
        if (older >= 0)
            change.Records[older] = entry;
        else if (!change.Records.Contains(entry))
            change.Records.Add(entry);
        return true;
    }

    private static async Task<IReadOnlyList<INamedTypeSymbol>> PersistentTypesAsync(Solution solution, CancellationToken ct)
    {
        var types = new List<INamedTypeSymbol>();
        foreach (var project in solution.Projects)
            if (project.Language == LanguageNames.CSharp && await project.GetCompilationAsync(ct).ConfigureAwait(false) is { } compilation)
                types.AddRange(RegistrySourceTypes.In(compilation.Assembly.GlobalNamespace, ct).Where(SpoMetadataGenerator.IsPersistentParent));
        return types;
    }

    private static AttributeArgumentSyntax? NumberArgument(AttributeSyntax attribute) => attribute.ArgumentList?.Arguments
        .FirstOrDefault(static argument => argument.NameEquals is null && (argument.NameColon is null || argument.NameColon.Name.Identifier.ValueText == "number"));

    private static AttributeSyntax ChangeNumber(AttributeSyntax attribute, int number)
    {
        var literal = SyntaxFactory.LiteralExpression(SyntaxKind.NumericLiteralExpression, SyntaxFactory.Literal(number));
        if (NumberArgument(attribute) is { } existing)
            return attribute.ReplaceNode(existing.Expression, literal.WithTriviaFrom(existing.Expression));
        var arguments = attribute.ArgumentList ?? SyntaxFactory.AttributeArgumentList();
        return attribute.WithArgumentList(arguments.WithArguments(arguments.Arguments.Insert(0, SyntaxFactory.AttributeArgument(literal))));
    }

    private sealed record RegistryChange(RegistryEdit Edit, List<IdRecord> Records);

    private sealed record PreparedSite(IPropertySymbol Property, RegistryChange? Registry, RegistryDeclaration? Declaration, int Minimum,
        HashSet<int> Numbers, HashSet<int> LiveOthers);
}

internal sealed record FieldNumberSite(DocumentId Document, string? Path, TextSpan Span, IPropertySymbol Property, bool AddAttribute);
