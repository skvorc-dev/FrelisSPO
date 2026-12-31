using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Frelis.SPO.Generators;

/// <summary>Warns when a class overrides only the async form of a lifecycle hook (SPO0044, D-78).</summary>
/// <remarks>
/// A sync commit calls only sync forms and never blocks on async code, so it refuses such a class at runtime. The warning is reported on
/// the async override of the class that declares it, when neither that class nor a parent in the same compilation overrides the sync form.
/// A parent in another assembly is not inspected (step F2b).
/// </remarks>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class AsyncOnlyHookAnalyzer : DiagnosticAnalyzer
{
    /// <inheritdoc/>
    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics { get; } = [Diagnostics.AsyncOnlyHook];

    /// <inheritdoc/>
    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterSymbolAction(Analyze, SymbolKind.NamedType);
    }

    private static void Analyze(SymbolAnalysisContext context)
    {
        if (context.Symbol is not INamedTypeSymbol { TypeKind: TypeKind.Class } type)
            return;

        var own = Hooks.OwnOverrides(type).ToList();
        if (own.Count == 0)
            return;

        var chainNames = new HashSet<string>(
            Hooks.ApplicationChain(type).SelectMany(Hooks.OwnOverrides).Select(o => o.Method.Name), StringComparer.Ordinal);
        foreach (var (sync, async) in Hooks.Pairs)
        {
            if (chainNames.Contains(sync))
                continue;
            foreach (var (method, _) in own)
                if (method.Name == async && method.Locations.Length > 0)
                    context.ReportDiagnostic(Diagnostic.Create(Diagnostics.AsyncOnlyHook, method.Locations[0], type.Name, async, sync));
        }
    }
}
