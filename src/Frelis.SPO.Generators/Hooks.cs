using Microsoft.CodeAnalysis;

namespace Frelis.SPO.Generators;

/// <summary>The lifecycle hooks of the entity root (D-78) and how to find their overrides in a class chain.</summary>
/// <remarks>The bits equal <c>SpoHookMask</c> in Abstractions; the generator does not reference Abstractions, so they are kept in step by hand.</remarks>
internal static class Hooks
{
    private const string RootType = "Frelis.SPO.Abstractions.Entities.SPOLiteObject";
    private const string EntitiesNamespace = "Frelis.SPO.Abstractions.Entities";
    internal const string HookAttribute = "Frelis.SPO.Abstractions.Metadata.SpoHookAttribute";

    /// <summary>The <c>SpoHookSide.Both</c> value: the side of an override without <c>[SpoHook]</c>.</summary>
    internal const int BothSide = 3;

    /// <summary>The hooks the setter itself calls (<c>OnChanged</c>, <c>OnChanging</c>); the generator hands their bits to the object as <c>SpoSetterHooks</c>.</summary>
    internal const int SetterBits = (1 << 13) | (1 << 14);

    /// <summary>The bit of each overridable hook method, by name; names are unique on the root.</summary>
    internal static readonly IReadOnlyDictionary<string, int> Bits = new Dictionary<string, int>(StringComparer.Ordinal)
    {
        ["AfterConstruction"] = 1 << 0,
        ["OnSaving"] = 1 << 1,
        ["OnSavingAsync"] = 1 << 2,
        ["OnSavingServer"] = 1 << 3,
        ["OnSavingServerAsync"] = 1 << 4,
        ["OnSaved"] = 1 << 5,
        ["OnSavedAsync"] = 1 << 6,
        ["OnDeleting"] = 1 << 7,
        ["OnDeletingAsync"] = 1 << 8,
        ["OnDeleted"] = 1 << 9,
        ["OnDeletedAsync"] = 1 << 10,
        ["OnLoading"] = 1 << 11,
        ["OnLoaded"] = 1 << 12,
        ["OnChanged"] = 1 << 13,
        ["OnChanging"] = 1 << 14,
    };

    /// <summary>The hooks with both forms, as (sync, async) method names.</summary>
    internal static readonly (string Sync, string Async)[] Pairs =
    [
        ("OnSaving", "OnSavingAsync"),
        ("OnSavingServer", "OnSavingServerAsync"),
        ("OnSaved", "OnSavedAsync"),
        ("OnDeleting", "OnDeletingAsync"),
        ("OnDeleted", "OnDeletedAsync"),
    ];

    /// <summary>The class and its parents that the application declares: the framework levels and the root declare hooks, they do not override them.</summary>
    internal static IEnumerable<INamedTypeSymbol> ApplicationChain(INamedTypeSymbol symbol)
    {
        for (var type = symbol; type is not null && type.SpecialType != SpecialType.System_Object; type = type.BaseType)
        {
            if (type.ContainingNamespace?.ToDisplayString() == EntitiesNamespace)
                yield break;
            yield return type;
        }
    }

    /// <summary>The hook overrides a type declares itself, with their bits.</summary>
    internal static IEnumerable<(IMethodSymbol Method, int Bit)> OwnOverrides(INamedTypeSymbol type)
    {
        foreach (var member in type.GetMembers())
            if (member is IMethodSymbol { IsOverride: true, MethodKind: MethodKind.Ordinary } method
                && Bits.TryGetValue(method.Name, out var bit)
                && OverridesRoot(method))
                yield return (method, bit);
    }

    /// <summary>The side an override declares with <c>[SpoHook]</c>, or <see cref="BothSide"/> without one.</summary>
    internal static int SideOf(IMethodSymbol method)
    {
        foreach (var attribute in method.GetAttributes())
            if (attribute.AttributeClass?.ToDisplayString() == HookAttribute
                && attribute.ConstructorArguments.Length > 0
                && attribute.ConstructorArguments[0].Value is int side)
                return side;
        return BothSide;
    }

    /// <summary>The <c>SpoHookSide.Server</c> bit.</summary>
    internal const int ServerSide = 2;

    /// <summary>The <c>SpoHookMask</c> bits of the server saving hook, sync and async.</summary>
    internal const int ServerSavingBits = (1 << 3) | (1 << 4);

    /// <summary>The <c>SpoLockMode</c> value of <c>[SpoHook(…, Lock = …)]</c> on an override, or 0 (<c>None</c>) without one (D-86).</summary>
    internal static int LockOf(IMethodSymbol method)
    {
        foreach (var attribute in method.GetAttributes())
            if (attribute.AttributeClass?.ToDisplayString() == HookAttribute)
                foreach (var named in attribute.NamedArguments)
                    if (named.Key == "Lock" && named.Value.Value is int mode)
                        return mode;
        return 0;
    }

    private static bool OverridesRoot(IMethodSymbol method)
    {
        var current = method;
        while (current.OverriddenMethod is { } overridden)
            current = overridden;
        return current.ContainingType?.ToDisplayString() == RootType;
    }
}
