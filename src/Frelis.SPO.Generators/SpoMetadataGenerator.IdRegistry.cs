using System.Collections.Immutable;
using System.IO;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;
using Frelis.SPO.Generators.Registry;
using Frelis.SPO.Generators.Resources;

namespace Frelis.SPO.Generators;

// D-97: Compare the parsed additional file with compact, value-equal facts about source declarations. Registry checks need no
// compilation in the combined step, and run separately from metadata emission.

public sealed partial class SpoMetadataGenerator
{
    internal const string RegistryFileName = "spo-ids.json";
    private const string RegistryModeProperty = "build_property.SpoIdRegistry";

    internal const string RegistryChecksTrackingName = "SpoIdRegistryChecks";

    private IncrementalValueProvider<ImmutableArray<(string Path, RegistryRead Read, LinePosition Position)>> InitializeIdRegistry(
        IncrementalGeneratorInitializationContext context, IncrementalValueProvider<string> assemblyName)
    {
        // One registry per solution, found by walking up from the project folder or named by SpoIdRegistryPath: either way the props
        // adds it as an additional file, so the step knows it by its name. The parsed text is equatable and never combined with the
        // whole compilation, so an unchanged registry keeps the step cached (card P1.F2c-2.1b).
        var registry = context.AdditionalTextsProvider
            .Where(static text => string.Equals(Path.GetFileName(text.Path), RegistryFileName, StringComparison.Ordinal))
            .Select(static (text, cancellationToken) =>
            {
                var source = text.GetText(cancellationToken);
                var read = IdRegistryReader.Read(source?.ToString() ?? string.Empty);
                // The line and column of the first violation, in the registry file itself; the reader gives the offset only.
                var position = source is null || !read.IsMalformed ? new LinePosition(0, 0) : source.Lines.GetLinePosition(read.Offset);
                return (Path: text.Path, Read: read, Position: position);
            })
            .Collect();
        var mode = context.AnalyzerConfigOptionsProvider
            .Select(static (options, _) => options.GlobalOptions.TryGetValue(RegistryModeProperty, out var value) ? value : null);
        var input = registry.Combine(mode);
        context.RegisterSourceOutput(input, static (spc, settings) => ReportRegistry(spc, settings.Left, settings.Right));

        var entities = context.SyntaxProvider.ForAttributeWithMetadataName(EntityAttribute, static (node, _) => node is ClassDeclarationSyntax,
            static (syntax, ct) => RegistryDeclarationOf(syntax, sharedBase: false, ct)).Collect();
        var bases = context.SyntaxProvider.ForAttributeWithMetadataName(BaseClassAttribute, static (node, _) => node is ClassDeclarationSyntax,
            static (syntax, ct) => RegistryDeclarationOf(syntax, sharedBase: true, ct)).Collect();
        var modules = context.SyntaxProvider.CreateSyntaxProvider(static (node, _) => node is ClassDeclarationSyntax { BaseList: not null } type
                && type.Identifier.ValueText.EndsWith("Module", StringComparison.Ordinal),
            static (syntax, ct) => RegistryModuleLocation(syntax, ct)).Where(static location => location is not null).Collect();
        var declarations = entities.Combine(bases).Select(static (sources, _) => new EquatableArray<RegistryDeclaration>(
            [.. sources.Left.Concat(sources.Right).OrderBy(static declaration => declaration.Name, StringComparer.Ordinal)]));
        var checks = input.Combine(declarations).Combine(modules).Combine(assemblyName)
            .Select(static (parts, ct) =>
            {
                var (((files, modeProperty), sources), anchors) = parts.Left;
                var assembly = parts.Right;
                var registryMode = IdRegistryModes.Of(modeProperty, files.Length > 0);
                if (registryMode == IdRegistryMode.Off || files.Length == 0)
                    return default(EquatableArray<RegistryCheckRun>);

                var fallback = anchors.OrderBy(static anchor => anchor?.FilePath, StringComparer.Ordinal).ThenBy(static anchor => anchor?.Span.Start)
                    .FirstOrDefault() ?? sources.Items.FirstOrDefault()?.Location;
                var severity = registryMode == IdRegistryMode.Enforce ? DiagnosticSeverity.Error : DiagnosticSeverity.Warning;
                var runs = ImmutableArray.CreateBuilder<RegistryCheckRun>();
                foreach (var file in files)
                {
                    ct.ThrowIfCancellationRequested();
                    if (file.Read.Registry is { } parsed)
                        runs.Add(new(file.Path, assembly, severity, IdRegistryChecks.Check(parsed, assembly, sources.Items, fallback)));
                }
                return new(runs.ToImmutable());
            }).WithTrackingName(RegistryChecksTrackingName);
        context.RegisterSourceOutput(checks.Combine(context.CompilationProvider).Combine(registry), static (spc, input) =>
        {
            var ((runs, compilation), files) = input;
            var records = AdviceRegistry(files);
            ILookup<string, INamedTypeSymbol>? owners = null;
            foreach (var run in runs.Items)
                foreach (var finding in run.Findings.Items)
                {
                    LocalizableString? advice = null;
                    if (ReferenceEquals(finding.Descriptor, Diagnostics.RegistryRetired))
                    {
                        if (finding.Record is FieldIdRecord field)
                        {
                            owners ??= RegistrySourceTypes.In(compilation.Assembly.GlobalNamespace, spc.CancellationToken)
                                .Where(IsPersistentParent).ToLookup(static type => type.ToDisplayString(SymbolDisplayFormat.CSharpErrorMessageFormat), StringComparer.Ordinal);
                            var property = owners[field.Owner].SelectMany(owner => owner.GetMembers(field.Name)).OfType<IPropertySymbol>().FirstOrDefault();
                            advice = FieldNumberAdvice(compilation, property, records, add: false, spc.CancellationToken);
                        }
                        else if (finding.Record is EntityIdRecord entity)
                            advice = DiagnosticMessages.Localizable(entity.Id.StartsWith("clr:", StringComparison.Ordinal) ? "RenameRetiredBaseClass" : "ReplaceRetiredEntityId");
                    }
                    spc.ReportDiagnostic(finding.ToDiagnostic(run.Path, run.Assembly, run.Severity, advice));
                }
        });
        return registry;
    }

    private sealed record RegistryCheckRun(string Path, string Assembly, DiagnosticSeverity Severity, EquatableArray<RegistryFinding> Findings);

    private static RegistryDeclaration RegistryDeclarationOf(GeneratorAttributeSyntaxContext context, bool sharedBase, CancellationToken ct)
    {
        var symbol = (INamedTypeSymbol)context.TargetSymbol;
        var declaration = (ClassDeclarationSyntax)context.TargetNode;
        var attribute = context.Attributes[0];
        return DescribeRegistryDeclaration(symbol, attribute, sharedBase,
            attribute.ApplicationSyntaxReference?.GetSyntax(ct).GetLocation() ?? declaration.Identifier.GetLocation(), ct);
    }

    internal static RegistryDeclaration? DescribeRegistryDeclaration(INamedTypeSymbol symbol, CancellationToken ct)
    {
        var attribute = symbol.GetAttributes().FirstOrDefault(static item =>
            item.AttributeClass?.ToDisplayString() is EntityAttribute or BaseClassAttribute);
        if (attribute is null || symbol.Locations.FirstOrDefault(static location => location.IsInSource) is not { } location)
            return null;
        return DescribeRegistryDeclaration(symbol, attribute, attribute.AttributeClass?.ToDisplayString() == BaseClassAttribute, location, ct);
    }

    internal static INamedTypeSymbol RegistryRootOf(INamedTypeSymbol symbol, bool sharedBase)
    {
        while (symbol.BaseType is { } parent && (sharedBase ? IsBaseClassType(parent) : IsEntityClass(parent)))
            symbol = parent;
        return symbol;
    }

    private static RegistryDeclaration DescribeRegistryDeclaration(INamedTypeSymbol symbol, AttributeData attribute, bool sharedBase,
        Location location, CancellationToken ct)
    {
        var name = symbol.ToDisplayString(SymbolDisplayFormat.CSharpErrorMessageFormat);
        var root = RegistryRootOf(symbol, sharedBase);
        var id = sharedBase ? "clr:" + name : attribute.ConstructorArguments.FirstOrDefault().Value is string raw
            && Guid.TryParse(raw, out var parsed) && parsed != Guid.Empty ? parsed.ToString("D") : null;
        var fields = ImmutableArray.CreateBuilder<RegistryField>();
        foreach (var member in symbol.GetMembers().OfType<IPropertySymbol>())
        {
            ct.ThrowIfCancellationRequested();
            if (member.IsIndexer || member.IsStatic)
                continue;
            var field = member.GetAttributes().FirstOrDefault(static item => item.AttributeClass?.ToDisplayString() == FieldAttribute);
            if (field is not null)
                fields.Add(new(member.Name, field.ConstructorArguments.FirstOrDefault().Value is int number && number > 0 ? number : null,
                    LocationInfo.From(field.ApplicationSyntaxReference?.GetSyntax(ct).GetLocation() ?? member.Locations[0])));
        }
        var rootName = root.ToDisplayString(SymbolDisplayFormat.CSharpErrorMessageFormat);
        var sharedBaseRoots = ImmutableArray.CreateBuilder<RegistryScope>();
        for (var parent = root.BaseType; parent is not null; parent = parent.BaseType)
            if (IsBaseClassType(parent) && (parent.BaseType is not { } above || !IsBaseClassType(above)))
                sharedBaseRoots.Add(new(parent.ToDisplayString(SymbolDisplayFormat.CSharpErrorMessageFormat), parent.ContainingAssembly.Name));
        return new(name, rootName, root.ContainingAssembly.Name, id, LocationInfo.From(location), new(fields.ToImmutable()))
        {
            RootId = RegistryIdOf(root, sharedBase, rootName),
            SharedBaseRoots = new(sharedBaseRoots.ToImmutable()),
        };
    }

    private static string? RegistryIdOf(INamedTypeSymbol root, bool sharedBase, string rootName) => sharedBase ? "clr:" + rootName
        : root.GetAttributes().FirstOrDefault(static item => item.AttributeClass?.ToDisplayString() == EntityAttribute)?.ConstructorArguments
            .FirstOrDefault().Value is string raw && Guid.TryParse(raw, out var parsed) && parsed != Guid.Empty ? parsed.ToString("D") : null;

    private static LocationInfo? RegistryModuleLocation(GeneratorSyntaxContext context, CancellationToken ct)
    {
        var declaration = (ClassDeclarationSyntax)context.Node;
        return context.SemanticModel.GetDeclaredSymbol(declaration, ct) is INamedTypeSymbol type && type.AllInterfaces.Any(static contract =>
            contract.ToDisplayString() == "Frelis.SPO.Abstractions.Modules.ISpoModule") ? LocationInfo.From(declaration.Identifier.GetLocation()) : null;
    }

    private static void ReportRegistry(SourceProductionContext spc, ImmutableArray<(string Path, RegistryRead Read, LinePosition Position)> files, string? modeProperty)
    {
        var mode = IdRegistryModes.Of(modeProperty, files.Length > 0);
        if (mode == IdRegistryMode.Off)
            return;
        foreach (var file in files)
            if (file.Read.IsMalformed)
            {
                // The location carries the line and column of the first violation; the message its reason, in the developer's language.
                var location = Location.Create(file.Path, new TextSpan(file.Read.Offset, 0), new LinePositionSpan(file.Position, file.Position));
                spc.ReportDiagnostic(Diagnostic.Create(Diagnostics.MalformedRegistry, location,
                    mode == IdRegistryMode.Enforce ? DiagnosticSeverity.Error : DiagnosticSeverity.Warning,
                    null, null, DiagnosticMessages.Get("SPO0097_Reason" + file.Read.Reason)));
            }
    }
}
