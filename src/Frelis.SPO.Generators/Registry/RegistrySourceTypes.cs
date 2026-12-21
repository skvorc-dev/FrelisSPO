using System.Collections.Generic;
using System.Threading;
using Microsoft.CodeAnalysis;

namespace Frelis.SPO.Generators.Registry;

internal static class RegistrySourceTypes
{
    public static IEnumerable<INamedTypeSymbol> In(INamespaceOrTypeSymbol container, CancellationToken ct)
    {
        foreach (var type in container.GetTypeMembers())
        {
            ct.ThrowIfCancellationRequested();
            yield return type;
            foreach (var nested in In(type, ct))
                yield return nested;
        }
        if (container is INamespaceSymbol space)
            foreach (var child in space.GetNamespaceMembers())
                foreach (var type in In(child, ct))
                    yield return type;
    }
}
