using Frelis.SPO.Abstractions.Entities;

namespace Frelis.SPO.Abstractions.ObjectSpace;

/// <summary>One link of a many-to-many association that a commit added or removed (D-83).</summary>
/// <remarks>It names the association and the keys of both ends; it never carries property values. Experimental (D-64).</remarks>
/// <param name="Association">The association name both ends carry.</param>
/// <param name="First">The key of the end whose class name sorts first (ordinal).</param>
/// <param name="Second">The key of the other end.</param>
/// <param name="Added"><see langword="true"/> when the link was added, <see langword="false"/> when it was removed.</param>
public readonly record struct SpoLinkChange(string Association, SpoKeyValue First, SpoKeyValue Second, bool Added);
