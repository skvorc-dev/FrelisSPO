using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.Linq;
using Frelis.SPO.Generators.Registry;
using Frelis.SPO.Generators.Resources;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Text;

namespace Frelis.SPO.Generators;

public sealed partial class SpoMetadataGenerator
{
    private static bool HasFieldNumberAdvice(DiagnosticDescriptor descriptor) => descriptor.Id is "SPO0004" or "SPO0011" or "SPO0052" or "SPO0080" or "SPO0085";

    private static void ReportFieldNumberDiagnostics(SourceProductionContext context, IEnumerable<EntityModel> models, Compilation compilation,
        ImmutableArray<(string Path, RegistryRead Read, LinePosition Position)> registry)
    {
        var pending = models.SelectMany(static model => model.Diagnostics.Items.Concat(model.Warnings.Items)
            .Where(static diagnostic => HasFieldNumberAdvice(diagnostic.Descriptor)).Select(diagnostic => (model.DisplayName, Diagnostic: diagnostic))).ToArray();
        if (pending.Length == 0)
            return;

        var types = RegistrySourceTypes.In(compilation.Assembly.GlobalNamespace, context.CancellationToken)
            .Where(IsPersistentParent).ToLookup(static type => type.ToDisplayString(), StringComparer.Ordinal);
        var records = AdviceRegistry(registry);
        foreach (var (typeName, diagnostic) in pending)
        {
            context.CancellationToken.ThrowIfCancellationRequested();
            var args = diagnostic.Args.Items.ToList<object?>();
            var add = diagnostic.Descriptor.Id == "SPO0052";
            var property = types[typeName].SelectMany(type => type.GetMembers((string)args[add ? 1 : 0]!)).OfType<IPropertySymbol>().FirstOrDefault();
            if (diagnostic.Descriptor.Id == "SPO0004")
                args[2] = DiagnosticMessages.Localizable("SPO0004_Reason" + args[2]);
            args.Add(FieldNumberAdvice(compilation, property, records, add, context.CancellationToken));
            var location = property?.Locations.FirstOrDefault(static item => item.IsInSource) ?? diagnostic.Location.ToLocation();
            context.ReportDiagnostic(Diagnostic.Create(diagnostic.Descriptor, location, args.ToArray()));
        }
    }

    private static IReadOnlyCollection<IdRecord>? AdviceRegistry(ImmutableArray<(string Path, RegistryRead Read, LinePosition Position)> registry) =>
        registry.Length == 0 ? [] : registry.Length == 1 && registry[0].Read.Registry is { } parsed ? parsed.Records.Items : null;

    private static LocalizableString FieldNumberAdvice(Compilation compilation, IPropertySymbol? property, IReadOnlyCollection<IdRecord>? records,
        bool add, System.Threading.CancellationToken cancellationToken)
    {
        if (property is null || records is null)
            return DiagnosticMessages.Localizable(add ? "AddFieldNumberUnavailable" : "ReplaceFieldNumberUnavailable");
        var types = FieldNumberScope.KnownTypes(compilation, property.ContainingType, cancellationToken);
        var scope = FieldNumberScope.Of(property, types, records);
        return FieldNumberScope.Next(scope.Minimum, scope.Numbers) is { } next
            ? DiagnosticMessages.Localizable(add ? "AddFieldNumber" : "ReplaceFieldNumber", next.ToString(CultureInfo.InvariantCulture))
            : DiagnosticMessages.Localizable("FieldNumberExhausted");
    }
}
