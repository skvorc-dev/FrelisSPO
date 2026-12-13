using System.Collections.Immutable;
using System.Composition;
using System.Globalization;
using Frelis.SPO.CodeFixes.Resources;
using Frelis.SPO.Generators;
using Frelis.SPO.Generators.Registry;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeActions;
using Microsoft.CodeAnalysis.CodeFixes;

namespace Frelis.SPO.CodeFixes;

[ExportCodeFixProvider(LanguageNames.CSharp, Name = nameof(SynchronizeRegistryCodeFix),
    DocumentKinds = [nameof(TextDocumentKind.Document), nameof(TextDocumentKind.AdditionalDocument)]), Shared]
internal sealed class SynchronizeRegistryCodeFix : CodeFixProvider
{
    private readonly Func<DateTimeOffset> clock;

    public SynchronizeRegistryCodeFix() : this(static () => DateTimeOffset.UtcNow) { }

    internal SynchronizeRegistryCodeFix(Func<DateTimeOffset> clock) => this.clock = clock;

    public override ImmutableArray<string> FixableDiagnosticIds { get; } = ["SPO0194", "SPO0195", "SPO0196"];

    public override FixAllProvider? GetFixAllProvider() => null;

    public override async Task RegisterCodeFixesAsync(CodeFixContext context)
    {
        var project = context.TextDocument.Project;
        var paths = new HashSet<string>(context.Diagnostics.Select(static diagnostic =>
            diagnostic.Properties.TryGetValue("registryPath", out var path) ? path : null).OfType<string>(), StringComparer.Ordinal);
        var documents = RegistryEdit.Find(project).Where(document => paths.Contains(document.FilePath ?? document.Name)).ToArray();
        if (documents.Length != 1 || await RegistryEdit.ReadAsync(documents[0], context.CancellationToken).ConfigureAwait(false) is not { } edit)
            return;

        context.RegisterCodeFix(CodeAction.Create(CodeFixMessages.Get("SynchronizeRegistry"),
            ct => SynchronizeAsync(project.Solution, edit, ct), nameof(SynchronizeRegistryCodeFix)), context.Diagnostics);
    }

    private async Task<Solution> SynchronizeAsync(Solution solution, RegistryEdit edit, CancellationToken ct)
    {
        var findings = new List<RegistryFinding>();
        var owners = new List<(string Assembly, RegistryDeclaration Declaration)>();
        // Projects that share an assembly name (one per target framework, for example) see different conditional code: a record is
        // stale only when every one of them reports it, and an incomplete project keeps its assembly's records.
        var staleByAssembly = new Dictionary<string, HashSet<IdRecord>>(StringComparer.Ordinal);
        var incomplete = new HashSet<string>(StringComparer.Ordinal);
        foreach (var projectId in edit.Documents.Select(static document => document.ProjectId).Distinct())
        {
            if (solution.GetProject(projectId) is not { } project || await project.GetCompilationAsync(ct).ConfigureAwait(false) is not { } compilation)
                continue;
            // Declaration diagnostics include an attribute that does not bind, so a mistyped [SpoField] does not read as a removed field.
            // Parse diagnostics are not among them (an unterminated comment hides whole declarations), so they are read from the trees.
            if (compilation.GetDeclarationDiagnostics(ct).Any(static diagnostic => diagnostic.Severity == DiagnosticSeverity.Error)
                || compilation.SyntaxTrees.Any(tree => tree.GetDiagnostics(ct).Any(static diagnostic => diagnostic.Severity == DiagnosticSeverity.Error)))
            {
                incomplete.Add(compilation.Assembly.Name); // An incomplete declaration should not retire a recorded identity.
                continue;
            }
            var declarations = new List<RegistryDeclaration>();
            foreach (var type in RegistrySourceTypes.In(compilation.Assembly.GlobalNamespace, ct))
                if (SpoMetadataGenerator.DescribeRegistryDeclaration(type, ct) is { } declaration)
                    declarations.Add(declaration);
            owners.AddRange(declarations.Select(declaration => (compilation.Assembly.Name, declaration)));
            var checks = IdRegistryChecks.Check(edit.Registry, compilation.Assembly.Name, declarations, fallback: null).Items;
            findings.AddRange(checks.Where(static finding => finding.Descriptor != Diagnostics.RegistryStale));
            var projectStale = checks.Where(static finding => finding.Descriptor == Diagnostics.RegistryStale).Select(static finding => finding.Record);
            if (staleByAssembly.TryGetValue(compilation.Assembly.Name, out var assemblyStale))
                assemblyStale.IntersectWith(projectStale);
            else
                staleByAssembly.Add(compilation.Assembly.Name, [.. projectStale]);
        }

        var today = clock().UtcDateTime.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var stale = new HashSet<IdRecord>(staleByAssembly.Where(entry => !incomplete.Contains(entry.Key)).SelectMany(static entry => entry.Value));
        var records = edit.Registry.Records.Items.Select(record => !stale.Contains(record) ? record : record switch
        {
            FieldIdRecord field => field with { Status = IdRecordStatus.Retired, RetiredOn = today },
            EntityIdRecord entity => entity with { Status = IdRecordStatus.Retired }, // The entity format has a creation date only.
            _ => record,
        }).ToList();
        // A project that does not compile hides its declarations, which may claim the same id or field number for another class or field:
        // nothing new is claimed until every project of the registry can be read, so a claim never wins over a declaration not yet seen.
        var missing = incomplete.Count > 0 ? Array.Empty<IdRecord>()
            : findings.Where(static finding => finding.Descriptor == Diagnostics.RegistryMissing).Select(static finding => finding.Record).Distinct().ToArray();
        var claimedIds = new HashSet<string>(records.OfType<EntityIdRecord>().Select(static entity => CanonicalId(entity.Id)), StringComparer.Ordinal);
        foreach (var group in missing.OfType<EntityIdRecord>().GroupBy(static entity => CanonicalId(entity.Id), StringComparer.Ordinal))
            if (group.Count() == 1 && claimedIds.Add(group.Key))
                records.Add(group.Single() with { CreatedOn = today });

        // A record of an older file does not say whose root it belongs to; where the entity records name one assembly it is filled in.
        // This follows the entities just added, so a root whose entity this run claims is attributed too.
        var entityRecords = records.OfType<EntityIdRecord>().ToArray();
        // A project that was skipped hides the names its roots answer to now, so attribution would pick the wrong owner of a renamed root
        // and the record would never be reconsidered: nothing is attributed until every project of the registry can be read.
        var currentNames = IdRegistryChecks.CurrentNames(owners);
        for (var index = 0; index < records.Count && incomplete.Count == 0; index++)
            if (records[index] is FieldIdRecord { RootAssembly: null } unattributed)
                records[index] = IdRegistryChecks.Attributed(unattributed, entityRecords, currentNames);

        var knownIds = new HashSet<(string Assembly, string Id)>(records.OfType<EntityIdRecord>()
            .Where(static entity => entity.Status == IdRecordStatus.Active).Select(static entity => (entity.Assembly, CanonicalId(entity.Id))));
        var knownOwners = new HashSet<(string Name, string Root, string RootAssembly)>(owners.Where(owner => owner.Declaration.Id is { } id && knownIds.Contains((owner.Assembly, CanonicalId(id))))
            .Select(static owner => (owner.Declaration.Name, owner.Declaration.Root, owner.Declaration.RootAssembly)));
        // A number is claimed for a root once; a record of an older file (no root assembly) claims it for every root of that name.
        var claimedFields = new HashSet<(string Root, int Number, string? RootAssembly)>(records.OfType<FieldIdRecord>()
            .Select(static field => (field.Root, field.Number, field.RootAssembly)));
        foreach (var group in missing.OfType<FieldIdRecord>().GroupBy(static field => (field.Root, field.Number, field.RootAssembly)))
        {
            if (group.Count() != 1)
                continue;
            var field = group.Single();
            if (knownOwners.Contains((field.Owner, field.Root, field.RootAssembly ?? string.Empty))
                && !claimedFields.Contains((field.Root, field.Number, null)) && claimedFields.Add(group.Key))
                records.Add(field);
        }

        return edit.Apply(solution, records);
    }

    private static string CanonicalId(string id) => Guid.TryParse(id, out var guid) ? guid.ToString("D") : id;
}
