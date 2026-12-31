using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Frelis.SPO.Generators;

/// <summary>Reports a class that implements <c>ISpoModule</c> but whose name does not end in <c>Module</c> (D-36).</summary>
/// <remarks>
/// Checks every class that implements the interface, abstract ones included, directly or through a base class.
/// It does not check that a module is registered; <c>AddModule</c> enforces that through its constraint.
/// </remarks>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class ModuleNameAnalyzer : DiagnosticAnalyzer
{
    private const string ModuleNamespace = "Frelis.SPO.Abstractions.Modules";
    private const string ModuleInterface = "ISpoModule";
    private const string ModuleSuffix = "Module";

    /// <inheritdoc/>
    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics { get; } =
        [Diagnostics.ModuleNameMustEndInModule];

    /// <inheritdoc/>
    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterSymbolAction(Analyze, SymbolKind.NamedType);
    }

    private static void Analyze(SymbolAnalysisContext context)
    {
        var type = (INamedTypeSymbol)context.Symbol;
        if (type.TypeKind != TypeKind.Class || type.Name.EndsWith(ModuleSuffix, StringComparison.Ordinal))
        {
            return;
        }

        if (!type.AllInterfaces.Any(IsModuleInterface))
        {
            return;
        }

        context.ReportDiagnostic(Diagnostic.Create(Diagnostics.ModuleNameMustEndInModule, type.Locations[0], type.Name));
    }

    private static bool IsModuleInterface(INamedTypeSymbol symbol) =>
        symbol.Name == ModuleInterface && symbol.ContainingNamespace.ToDisplayString() == ModuleNamespace;
}
