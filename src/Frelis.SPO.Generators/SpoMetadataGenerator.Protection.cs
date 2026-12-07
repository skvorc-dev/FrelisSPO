using System.Collections.Immutable;
using System.Globalization;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Frelis.SPO.Generators;

// Personal and confidential fields (D-93, card P1.F16.1): [SpoGdpr] and [SpoPrivacy] on a field become ProtectionMetadata on its
// PropertyMetadata, with the path of references to the data subject of a personal-data field. The generator only describes and checks;
// nothing is encrypted here. The path search has a twin over the metadata in Core (SubjectPathResolver), which activation runs: keep the two alike.
public sealed partial class SpoMetadataGenerator
{
    private const string GdprAttribute = "Frelis.SPO.Abstractions.Metadata.SpoGdprAttribute";
    private const string PrivacyAttribute = "Frelis.SPO.Abstractions.Metadata.SpoPrivacyAttribute";
    private const string DataSubjectAttribute = "Frelis.SPO.Abstractions.Metadata.SpoDataSubjectAttribute";
    private const int MaxSubjectPath = 3;

    /// <summary>The protection a field declares, or null; <c>[SpoGdpr]</c> wins when both are written, which is an error of its own.</summary>
    private static ProtectionModel? ProtectionOf(IPropertySymbol property)
    {
        var gdpr = NavigationAttribute(property, GdprAttribute);
        var attribute = gdpr ?? NavigationAttribute(property, PrivacyAttribute);
        if (attribute is null)
            return null;
        object? Argument(string name) => attribute.NamedArguments.FirstOrDefault(a => a.Key == name).Value.Value;
        var normalize = Argument("Normalize") is int n ? n : 0;
        var via = gdpr is null ? null : Argument("SubjectVia") as string;
        var from = gdpr is null ? null : Argument("RetentionFrom") as string;
        return new ProtectionModel(gdpr is not null, gdpr is not null && Argument("Retain") is true, Argument("Searchable") is true, normalize,
            string.IsNullOrEmpty(via) ? null : via)
        {
            // D-94: the descriptions are recorded as written, even an invalid one: the errors are reported separately and stop the build.
            Purpose = Argument("Purpose") as string,
            Retention = Argument("Retention") as string,
            RetentionFrom = string.IsNullOrEmpty(from) ? null : from,
            LegalBasis = gdpr is not null && Argument("LegalBasis") is int basis ? basis : 0,
            ExportExclude = gdpr is not null && Argument("ExportExclude") is true,
        };
    }

    /// <summary>What is wrong with the protection attributes of one property, with the names the message takes after the class and the property.</summary>
    private static List<(DiagnosticDescriptor Descriptor, string[] Args)> ProtectionProblems(IPropertySymbol property, CancellationToken ct)
    {
        var problems = new List<(DiagnosticDescriptor, string[])>();
        var gdpr = NavigationAttribute(property, GdprAttribute);
        var privacy = NavigationAttribute(property, PrivacyAttribute);
        if (gdpr is null && privacy is null)
            return problems;
        if (gdpr is not null && privacy is not null)
            problems.Add((Diagnostics.BothProtectionAttributes, []));
        // [SpoPrivacy] has no Retain, so the compiler refuses the argument too; this says why.
        if (privacy?.ApplicationSyntaxReference?.GetSyntax(ct) is AttributeSyntax { ArgumentList: { } arguments }
            && arguments.Arguments.Any(a => a.NameEquals?.Name.Identifier.ValueText == "Retain"))
            problems.Add((Diagnostics.PrivacyRetain, []));
        problems.AddRange(RetentionProblems(property, gdpr is not null, ct));
        if (property.Name == "Id")
            problems.Add((Diagnostics.ProtectedId, []));
        // D-93, card P1.F5d.11: a file property encrypts the content of its file, not its key; anything a file's content cannot honour
        // (a search hash, a retention of its own) stays refused with every other reference.
        else if (NavigationAttribute(property, KeyOfAttribute) is not null
            || (NavigationAttribute(property, AssociationAttribute) is not null && !IsProtectableFileProperty(property)))
            problems.Add((Diagnostics.ProtectedReference, []));
        else if (NavigationAttribute(property, FieldAttribute) is not null)
        {
            var protection = ProtectionOf(property)!; // Safe: one of the two attributes is there.
            if (ValueTypeSymbolOf(property.Type) is not null)
                problems.Add((Diagnostics.ProtectedUnsupportedType, [property.Type.ToDisplayString()]));
            // A type no field can have has its own error (SPO0002); here only the mapped types encryption does not take.
            else if (TryMapType(property.Type, out var typeExpression, out _, out var enumUnderlying, out _))
            {
                if (enumUnderlying is null && typeExpression == "global::System.TimeOnly")
                    problems.Add((Diagnostics.ProtectedUnsupportedType, [property.Type.ToDisplayString()]));
                else if (protection.Searchable && protection.Normalize != 0 && typeExpression != "string")
                    problems.Add((Diagnostics.NormalizeNotText, [property.Type.ToDisplayString()]));
            }
        }
        return problems;
    }

    private const string FileBaseClass = "Frelis.SPO.Abstractions.Files.SpoFileBase";

    /// <summary>Whether a property is a reference field to a file class (<c>SpoFile</c>, <c>SpoImage</c> or a class below them).</summary>
    private static bool IsFileProperty(IPropertySymbol property)
    {
        return NavigationAttribute(property, FieldAttribute) is not null && NavigationAttribute(property, AssociationAttribute) is not null
            && IsFileClass(property.Type);
    }

    // A file class (SpoFile, SpoImage or a class below them) has no references, so it is never a step towards a data subject; being a class of
    // another assembly, it would otherwise leave every path through its owner to activation.
    private static bool IsFileClass(ITypeSymbol type)
    {
        for (var named = type as INamedTypeSymbol; named is not null; named = named.BaseType)
            if (named.OriginalDefinition.ToDisplayString() == FileBaseClass)
                return true;
        return false;
    }

    // Card P1.F5d.11: the content of the file is encrypted; a search hash and a retention of its own have nothing to act on.
    private static bool IsProtectableFileProperty(IPropertySymbol property) =>
        IsFileProperty(property) && ProtectionOf(property) is { Searchable: false, Purpose: null, Retention: null, RetentionFrom: null };

    /// <summary>
    /// The protection of the content of a file property (card P1.F5d.11), with the path to the data subject of the owning class when the build
    /// can resolve it; null for any other property or a declaration with an error of its own. A path error is added to <paramref name="diagnostics"/>.
    /// </summary>
    private static ProtectionModel? ContentProtectionOf(IAssemblySymbol assembly, INamedTypeSymbol owner, IPropertySymbol property, string displayName,
        LocationInfo location, List<DiagnosticInfo> diagnostics, CancellationToken ct)
    {
        if (!IsFileProperty(property) || ProtectionOf(property) is not { } protection || ProtectionProblems(property, ct).Count > 0)
            return null;
        // A [SpoBaseClass] class has no subject of its own; activation resolves the path of each entity below it.
        if (!protection.IsPersonalData || !IsEntityClass(owner))
            return protection;
        var result = SubjectOf(assembly, owner, protection.SubjectVia, ct);
        if (result.Error is { } error)
            diagnostics.Add(new(error, location, result.Detail is null ? Args(displayName, property.Name) : Args(displayName, property.Name, result.Detail)));
        return result.Path is { } path ? protection with { PathKnown = true, Path = new(path) } : protection;
    }

    /// <summary>
    /// The rules about the protection attributes a class writes itself (SPO0108–SPO0114): on its own properties, on the members of the
    /// complex value types of its fields, and on the numbers it declares with their series fields.
    /// </summary>
    private static void AnalyzeProtection(INamedTypeSymbol symbol, string displayName, LocationInfo classLocation, List<DiagnosticInfo> diagnostics, CancellationToken ct)
    {
        foreach (var property in symbol.GetMembers().OfType<IPropertySymbol>().Where(p => p is { IsStatic: false, IsIndexer: false }))
        {
            ct.ThrowIfCancellationRequested();
            var location = LocationOf(property, classLocation);
            foreach (var (descriptor, args) in ProtectionProblems(property, ct))
                diagnostics.Add(new(descriptor, location, Args([displayName, property.Name, .. args])));

            // A member of a complex value type is a column of this table that the attribute would leave in plain text.
            if (NavigationAttribute(property, FieldAttribute) is not null && ValueTypeSymbolOf(property.Type) is { } valueType)
                foreach (var member in valueType.GetMembers().OfType<IPropertySymbol>())
                    if (ProtectionOf(member) is not null)
                        diagnostics.Add(new(Diagnostics.ProtectedUnsupportedType, location,
                            Args(displayName, property.Name + "." + member.Name, member.Type.ToDisplayString())));

            if (NavigationAttribute(property, ExportExcludeAttribute) is not null && ExportExcludeProblem(symbol, property))
                diagnostics.Add(new(Diagnostics.ExportExcludeMisplaced, location, Args(displayName, property.Name)));

            if (NavigationAttribute(property, SequentialAttribute) is not { } sequential)
                continue;
            if (ProtectionOf(property) is not null)
                diagnostics.Add(new(Diagnostics.ProtectedSequential, location, Args(displayName, property.Name)));
            var seriesBy = sequential.NamedArguments.FirstOrDefault(a => a.Key == "SeriesBy").Value;
            if (seriesBy.Kind != TypedConstantKind.Array || seriesBy.IsNull)
                continue;
            foreach (var name in seriesBy.Values.Select(v => v.Value as string ?? string.Empty).Distinct(StringComparer.Ordinal))
                if (name != property.Name && PropertyOfChain(symbol, name) is { } series && ProtectionOf(series) is not null)
                    diagnostics.Add(new(Diagnostics.ProtectedSequential, location, Args(displayName, name)));
        }
    }

    private static IPropertySymbol? PropertyOfChain(INamedTypeSymbol symbol, string name)
    {
        for (var type = symbol; type is not null; type = type.BaseType)
            if (type.GetMembers(name).OfType<IPropertySymbol>().FirstOrDefault() is { } property)
                return property;
        return null;
    }

    /// <summary>Whether the objects of a class are data subjects: <c>[SpoDataSubject]</c> on it or on an entity class above it.</summary>
    private static bool IsDataSubject(INamedTypeSymbol symbol)
    {
        for (var type = symbol; type is not null; type = type.BaseType)
            if (IsEntityClass(type) && NavigationAttribute(type, DataSubjectAttribute) is not null)
                return true;
        return false;
    }

    /// <summary>One reference a path may follow.</summary>
    private sealed record SubjectStep(string Name, int Number, INamedTypeSymbol Target);

    /// <summary>What the search found for one field of one class: a path, an error, or neither (only activation can tell).</summary>
    private sealed record SubjectResult(ImmutableArray<int>? Path, DiagnosticDescriptor? Error = null, string? Detail = null)
    {
        public static readonly SubjectResult Deferred = new((ImmutableArray<int>?)null);
    }

    /// <summary>
    /// Records the subject path of every personal-data field of an entity, own and inherited (SPO0116, SPO0118, SPO0119). A field whose
    /// declaration is wrong is left alone, so one mistake gives one error.
    /// </summary>
    private static void ResolveSubjects(IAssemblySymbol assembly, INamedTypeSymbol symbol, string displayName, LocationInfo classLocation,
        List<PropertyModel> properties, List<DiagnosticInfo> diagnostics, CancellationToken ct)
    {
        for (var i = 0; i < properties.Count; i++)
        {
            if (properties[i].Protection is not { IsPersonalData: true } protection)
                continue;
            var name = properties[i].Name;
            if (PropertyOfChain(symbol, name) is not { } property || ProtectionProblems(property, ct).Count > 0
                || ValueTypeSymbolOf(property.Type) is not null)
                continue;
            var result = SubjectOf(assembly, symbol, protection.SubjectVia, ct);
            if (result.Path is { } path)
                properties[i] = properties[i] with { Protection = protection with { PathKnown = true, Path = new(path) } };
            if (result.Error is null || ReportedByParent(assembly, symbol, property, protection.SubjectVia, ct))
                continue;
            var own = SymbolEqualityComparer.Default.Equals(property.ContainingType, symbol);
            var arguments = result.Detail is null ? Args(displayName, name) : Args(displayName, name, result.Detail);
            diagnostics.Add(new(result.Error, own ? LocationOf(property, classLocation) : classLocation, arguments));
        }
    }

    // An inherited field the persistent parent, compiled here, already reports is not reported again for each class below it.
    private static bool ReportedByParent(IAssemblySymbol assembly, INamedTypeSymbol symbol, IPropertySymbol property, string? via, CancellationToken ct)
    {
        if (EntityParentOf(symbol) is not { } parent || !SymbolEqualityComparer.Default.Equals(parent.ContainingAssembly, assembly))
            return false;
        for (var type = parent; type is not null; type = type.BaseType)
            if (SymbolEqualityComparer.Default.Equals(type, property.ContainingType))
                return SubjectOf(assembly, parent, via, ct).Error is not null;
        return false;
    }

    // The subject is the object itself when its class is a data subject; else the only path of at most three references to a data-subject
    // class, starting at the reference SubjectVia names when it is written. Only what this compilation sees in full is decided: a class of
    // another assembly may have references the compiler does not show, and activation sees the whole model.
    private static SubjectResult SubjectOf(IAssemblySymbol assembly, INamedTypeSymbol symbol, string? via, CancellationToken ct)
    {
        if (IsDataSubject(symbol))
            return via is null ? new(ImmutableArray<int>.Empty) : new(null, Diagnostics.SubjectViaInvalid, via);

        var search = new SubjectSearch(assembly, ct);
        var first = ReferencesOf(symbol);
        var unknown = !IsSeenInFull(assembly, symbol);
        if (via is not null)
        {
            first = first.Where(s => s.Name == via).ToList();
            if (first.Count == 0)
                return unknown ? SubjectResult.Deferred : new(null, Diagnostics.SubjectViaInvalid, via);
            unknown = false;
        }
        search.Unknown = unknown;
        search.Walk(first, [], new HashSet<ISymbol>(SymbolEqualityComparer.Default) { symbol });

        // Two paths are two paths, whatever else activation may find.
        if (search.Paths.Count > 1)
            return via is not null
                ? new(null, Diagnostics.SubjectViaInvalid, via)
                : new(null, Diagnostics.SubjectPathSeveral, string.Join("; ", search.Paths.Select(p => string.Join(".", p.Select(s => s.Name)))));
        if (search.Unknown || search.CrossesAssemblies)
            return SubjectResult.Deferred;
        if (search.Paths.Count == 1)
            return new(search.Paths[0].Select(s => s.Number).ToImmutableArray());
        // An abstract class has no objects of its own, and a class below it may add the reference that leads to a subject.
        if (via is not null)
            return new(null, Diagnostics.SubjectViaInvalid, via);
        return symbol.IsAbstract ? SubjectResult.Deferred : new(null, Diagnostics.SubjectPathMissing);
    }

    private sealed class SubjectSearch(IAssemblySymbol assembly, CancellationToken ct)
    {
        public List<List<SubjectStep>> Paths { get; } = [];

        /// <summary>Whether a class on the way has references this compilation may not see.</summary>
        public bool Unknown { get; set; }

        /// <summary>Whether a path found passes through a class of another assembly: activation resolves such a path.</summary>
        public bool CrossesAssemblies { get; private set; }

        public void Walk(IReadOnlyList<SubjectStep> steps, List<SubjectStep> path, HashSet<ISymbol> visited)
        {
            foreach (var step in steps)
            {
                ct.ThrowIfCancellationRequested();
                // A path visits no class twice, so a reference back (a parent of the same class) is no further path.
                if (!visited.Add(step.Target))
                    continue;
                path.Add(step);
                if (IsDataSubject(step.Target))
                {
                    Paths.Add([.. path]);
                    CrossesAssemblies |= path.Any(s => !SymbolEqualityComparer.Default.Equals(s.Target.ContainingAssembly, assembly));
                }
                else if (path.Count < MaxSubjectPath)
                {
                    Unknown |= !IsSeenInFull(assembly, step.Target);
                    Walk(ReferencesOf(step.Target), path, visited);
                }
                path.RemoveAt(path.Count - 1);
                visited.Remove(step.Target);
            }
        }
    }

    // A class and every persistent class above it are compiled here, so all their references are visible, private ones too.
    private static bool IsSeenInFull(IAssemblySymbol assembly, INamedTypeSymbol symbol)
    {
        for (var type = symbol; type is not null && IsPersistentParent(type); type = type.BaseType)
            if (!SymbolEqualityComparer.Default.Equals(type.ContainingAssembly, assembly))
                return false;
        return true;
    }

    // The reference fields of a class and of the persistent classes above it, root first and each class's in field-number order.
    private static List<SubjectStep> ReferencesOf(INamedTypeSymbol symbol)
    {
        var references = new List<SubjectStep>();
        for (var type = symbol; type is not null && IsPersistentParent(type); type = type.BaseType)
        {
            var own = new List<SubjectStep>();
            foreach (var property in type.GetMembers().OfType<IPropertySymbol>().Where(p => p is { IsStatic: false, IsIndexer: false }))
                if (NavigationAttribute(property, AssociationAttribute) is not null
                    && NavigationAttribute(property, FieldAttribute) is { ConstructorArguments.Length: > 0 } field
                    && field.ConstructorArguments[0].Value is int number && number > 0
                    && !IsFileClass(property.Type)
                    && ResolveTarget(property.Type.WithNullableAnnotation(NullableAnnotation.NotAnnotated), out _) is { } target)
                    own.Add(new SubjectStep(property.Name, number, target.Symbol));
            references.InsertRange(0, own.OrderBy(s => s.Number));
        }
        return references;
    }

    /// <summary>A <c>[SpoDataSubject]</c> class without <c>[SpoEntity]</c> has no rows to belong to anyone (SPO0115).</summary>
    private static DiagnosticInfo? AnalyzeDataSubject(GeneratorAttributeSyntaxContext ctx)
    {
        var symbol = (INamedTypeSymbol)ctx.TargetSymbol;
        if (IsEntityClass(symbol))
            return null;
        var written = ctx.Attributes[0].ApplicationSyntaxReference;
        var location = written is null ? ctx.TargetNode.GetLocation() : Location.Create(written.SyntaxTree, written.Span);
        return new(Diagnostics.DataSubjectNotEntity, LocationInfo.From(location), Args(symbol.ToDisplayString()));
    }

    private static string ProtectionExpression(ProtectionModel p)
    {
        var text = new StringBuilder("new ").Append(MetadataNamespace).Append(".ProtectionMetadata(").Append(p.IsPersonalData ? "true" : "false");
        if (p.Retain)
            text.Append(", retain: true");
        if (p.Searchable)
            text.Append(", searchable: true");
        // A value outside the enum is written as a cast in the source; the metadata constructor refuses it when the model is built.
        if (p.Normalize != 0)
            text.Append(", normalize: (").Append(MetadataNamespace).Append(".SpoNormalize)").Append(p.Normalize.ToString(CultureInfo.InvariantCulture));
        if (p.SubjectVia is not null)
            text.Append(", subjectVia: ").Append(SymbolDisplay.FormatLiteral(p.SubjectVia, quote: true));
        if (p.Purpose is not null)
            text.Append(", purpose: ").Append(SymbolDisplay.FormatLiteral(p.Purpose, quote: true));
        if (p.Retention is not null)
            text.Append(", retention: ").Append(SymbolDisplay.FormatLiteral(p.Retention, quote: true));
        if (p.RetentionFrom is not null)
            text.Append(", retentionFrom: ").Append(SymbolDisplay.FormatLiteral(p.RetentionFrom, quote: true));
        if (p.RetentionFromNumber is { } source)
            text.Append(", retentionFromField: ").Append(source.ToString(CultureInfo.InvariantCulture));
        if (p.LegalBasis != 0)
            text.Append(", legalBasis: (").Append(MetadataNamespace).Append(".SpoLegalBasis)").Append(p.LegalBasis.ToString(CultureInfo.InvariantCulture));
        if (p.ExportExclude)
            text.Append(", exportExclude: true");
        if (p.PathKnown)
            text.Append(", subjectPath: new int[] { ").Append(string.Join(", ", p.Path.Items)).Append(" }");
        return text.Append(')').ToString();
    }
}
