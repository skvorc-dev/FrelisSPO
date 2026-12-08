namespace Frelis.SPO.Abstractions.ObjectSpace;

/// <summary>Controls what an ObjectSpace copies when it clones an object and its owned graph.</summary>
public sealed class SpoCloneOptions
{
    /// <summary>Copies readable protected fields and the content of readable protected file properties. The default is false.</summary>
    public bool IncludeProtected { get; init; }

    /// <summary>Receives the source object being copied and returns the new key for its copy.</summary>
    /// <remarks>
    /// Called once per object with an application-assigned key, in graph order starting with the root. The result must have the CLR type
    /// of the key. Objects with a generated key use the usual new-object policy without calling this delegate.
    /// </remarks>
    public Func<object, object>? KeyFactory { get; init; }
}
