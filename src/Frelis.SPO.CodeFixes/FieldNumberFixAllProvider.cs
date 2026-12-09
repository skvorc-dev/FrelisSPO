using Frelis.SPO.CodeFixes.Resources;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeActions;
using Microsoft.CodeAnalysis.CodeFixes;

namespace Frelis.SPO.CodeFixes;

internal sealed class FieldNumberFixAllProvider : FixAllProvider
{
    public static readonly FieldNumberFixAllProvider Instance = new();

    private FieldNumberFixAllProvider() { }

    public override IEnumerable<FixAllScope> GetSupportedFixAllScopes() => [FixAllScope.Document, FixAllScope.Project, FixAllScope.Solution];

    public override async Task<CodeAction?> GetFixAsync(FixAllContext context)
    {
        var sites = new List<FieldNumberSite>();
        var projects = context.Scope == FixAllScope.Solution ? context.Solution.Projects : [context.Project];
        foreach (var project in projects.Where(static project => project.Language == LanguageNames.CSharp))
        {
            var diagnostics = context.Scope == FixAllScope.Document && context.Document is { } document
                ? await context.GetDocumentDiagnosticsAsync(document).ConfigureAwait(false)
                : await context.GetAllDiagnosticsAsync(project).ConfigureAwait(false);
            foreach (var diagnostic in diagnostics)
                if (await NextFieldNumberCodeFix.FindSiteAsync(project, diagnostic, context.CancellationToken).ConfigureAwait(false) is { } site)
                    sites.Add(site);
        }
        return sites.Count == 0 ? null : CodeAction.Create(CodeFixMessages.Get("NextFieldNumber"),
            ct => NextFieldNumberCodeFix.ApplyAsync(context.Solution, sites, ct), nameof(NextFieldNumberCodeFix));
    }
}
