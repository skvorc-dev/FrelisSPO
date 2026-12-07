using System.Runtime.CompilerServices;
using Frelis.SPO.Abstractions.ObjectSpace;

namespace Frelis.SPO.Security;

/// <summary>
/// Marks the ObjectSpaces of the role seeder, so that the hooks of the role tables let it replace what code defines while every other writer
/// is refused (card P1.F14.3). The marker lives in this assembly only: no application can set it.
/// </summary>
internal static class SeedMarker
{
    private static readonly ConditionalWeakTable<ISpoObjectSpace, object> Marked = new();

    internal static void Mark(ISpoObjectSpace space) => Marked.TryAdd(space, new object());

    internal static bool IsSeeding(ISpoObjectSpace space) => Marked.TryGetValue(space, out _);
}
