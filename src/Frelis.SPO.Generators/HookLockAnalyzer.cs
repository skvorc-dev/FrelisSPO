using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Frelis.SPO.Generators;

/// <summary>Reports <c>[SpoHook(Lock = …)]</c> on a hook for which no lock is ever taken (SPO0054, D-86).</summary>
/// <remarks>
/// The commit locks rows only in front of the server saving hook. A lock mode on any other hook, or on a server saving hook whose
/// side leaves the server out, would be silently ignored at run time, so it is an error at build time. The error is reported on the
/// override that carries the attribute, once, whatever classes derive from it.
/// </remarks>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class HookLockAnalyzer : DiagnosticAnalyzer
{
    /// <inheritdoc/>
    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics { get; } = [Diagnostics.HookLockMisplaced];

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
        foreach (var (method, bit) in Hooks.OwnOverrides(type))
        {
            if (Hooks.LockOf(method) == 0 || method.Locations.Length == 0)
                continue;
            if ((bit & Hooks.ServerSavingBits) == 0 || (Hooks.SideOf(method) & Hooks.ServerSide) == 0)
                context.ReportDiagnostic(Diagnostic.Create(Diagnostics.HookLockMisplaced, method.Locations[0], type.Name, method.Name));
        }
    }
}
