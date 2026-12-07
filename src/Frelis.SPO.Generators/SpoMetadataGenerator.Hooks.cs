using System.Collections.Immutable;
using System.Text;
using Microsoft.CodeAnalysis;

namespace Frelis.SPO.Generators;

public sealed partial class SpoMetadataGenerator
{
    // D-78: the hook mask ORs the overrides of the class and its parents in this compilation; the side of each bit comes from the most-derived
    // override, which the walk from the class upwards meets first. Parents in other assemblies come with step F2b.
    // The setter hooks (OnChanged) are also handed to the object itself, but only when every application parent is in this compilation.
    // D-86: the lock of the server saving hook comes from the same most-derived overrides; with both forms, the stronger one.
    internal static (int Mask, EquatableArray<HookSideModel> Sides, int? SetterHooks, int ServerHookLock) AnalyzeHooks(INamedTypeSymbol symbol)
    {
        var mask = 0;
        var sides = new List<HookSideModel>();
        var allKnown = true;
        var serverHookLock = 0;
        foreach (var type in Hooks.ApplicationChain(symbol))
        {
            allKnown &= SymbolEqualityComparer.Default.Equals(type.ContainingAssembly, symbol.ContainingAssembly);
            foreach (var (method, bit) in Hooks.OwnOverrides(type))
            {
                if ((mask & bit) != 0)
                    continue;
                mask |= bit;
                var side = Hooks.SideOf(method);
                sides.Add(new HookSideModel(bit, side));
                // A misplaced Lock is a build error of its own (SPO0054); only a lock that can act is recorded.
                if ((bit & Hooks.ServerSavingBits) != 0 && (side & Hooks.ServerSide) != 0)
                    serverHookLock = Math.Max(serverHookLock, Hooks.LockOf(method));
            }
        }
        return (mask, new(sides.OrderBy(s => s.Bit).ToImmutableArray()), allKnown ? mask & Hooks.SetterBits : null, serverHookLock);
    }

    private static void RenderHooks(StringBuilder sb, EntityModel model)
    {
        if (model.HookMask == 0)
            return;
        sb.Append("        Hooks = (").Append(MetadataNamespace).Append(".SpoHookMask)").Append(model.HookMask).AppendLine(",");
        sb.Append("        HookSides = new global::System.Collections.Generic.Dictionary<").Append(MetadataNamespace).Append(".SpoHookMask, ")
          .Append(MetadataNamespace).AppendLine(".SpoHookSide>");
        sb.AppendLine("        {");
        foreach (var side in model.HookSides.Items)
            sb.Append("            [(").Append(MetadataNamespace).Append(".SpoHookMask)").Append(side.Bit).Append("] = (")
              .Append(MetadataNamespace).Append(".SpoHookSide)").Append(side.Side).AppendLine(",");
        sb.AppendLine("        },");
        if (model.ServerHookLock != 0)
            sb.Append("        ServerHookLock = (global::Frelis.SPO.Abstractions.ObjectSpace.SpoLockMode)").Append(model.ServerHookLock).AppendLine(",");
    }
}
