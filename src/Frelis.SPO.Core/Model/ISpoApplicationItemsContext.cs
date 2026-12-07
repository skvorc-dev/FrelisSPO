using System.Collections.Frozen;
using Frelis.SPO.Abstractions.ObjectSpace;

namespace Frelis.SPO.Core.Model;

/// <summary>
/// A sealed context that can take the application items of a middle-tier request (card P1.F26.45). The security package implements it: its context
/// is the only kind a model with security admits, so the items are added to that kind and never by wrapping it.
/// </summary>
internal interface ISpoApplicationItemsContext : ISpoExecutionContext
{
    /// <summary>The same sealed context with <paramref name="items"/> as its application items.</summary>
    /// <param name="items">The items; their keys never use the reserved <c>spo.</c> prefix.</param>
    ISpoExecutionContext WithApplicationItems(FrozenDictionary<string, object?> items);
}
