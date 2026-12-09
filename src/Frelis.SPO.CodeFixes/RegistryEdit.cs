using System.Collections.Immutable;
using Frelis.SPO.Generators;
using Frelis.SPO.Generators.Registry;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Text;

namespace Frelis.SPO.CodeFixes;

internal sealed record RegistryEdit(SourceText Text, IdRegistry Registry, ImmutableArray<DocumentId> Documents)
{
    public static IEnumerable<TextDocument> Find(Project project) =>
        project.AdditionalDocuments.Where(static document => document.Name == SpoMetadataGenerator.RegistryFileName);

    public static async Task<RegistryEdit?> ReadAsync(TextDocument document, CancellationToken ct)
    {
        var text = await document.GetTextAsync(ct).ConfigureAwait(false);
        if (IdRegistryReader.Read(text.ToString()).Registry is not { } registry)
            return null;

        var linked = ImmutableArray.CreateBuilder<DocumentId>();
        foreach (var project in document.Project.Solution.Projects)
            foreach (var additional in Find(project))
                if (additional.Id == document.Id || (document.FilePath is { } path && additional.FilePath == path))
                {
                    var copy = await additional.GetTextAsync(ct).ConfigureAwait(false);
                    if (!text.ContentEquals(copy))
                        return null; // There is no single registry to edit when linked buffers disagree.
                    linked.Add(additional.Id);
                }
        return new(text, registry, linked.ToImmutable());
    }

    public Solution Apply(Solution solution, IReadOnlyList<IdRecord> records)
    {
        var replacement = SourceText.From(IdRegistryWriter.Write(records), Text.Encoding);
        foreach (var document in Documents)
            solution = solution.WithAdditionalDocumentText(document, replacement);
        return solution;
    }
}
