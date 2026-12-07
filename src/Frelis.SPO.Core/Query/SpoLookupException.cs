using Frelis.SPO.Core.Resources;

namespace Frelis.SPO.Core.Query;

/// <summary>Thrown when <c>ToLookupList</c> is called on an entity that cannot give a lookup list (card P1.F18.5c).</summary>
/// <remarks>The message names the entity (and the property); never SQL text or values.</remarks>
public sealed class SpoLookupException : Exception
{
    /// <summary>The same code in every language.</summary>
    public const string ErrorCode = "SPO1281";

    private SpoLookupException(string message) : base(message) { }

    /// <summary>The stable error code, <see cref="ErrorCode"/>.</summary>
    public string Code => ErrorCode;

    internal static SpoLookupException NoDefaultProperty(string entity) => new(CoreMessages.LookupNoDefaultProperty(entity));

    internal static SpoLookupException NotText(string entity, string property) => new(CoreMessages.LookupDefaultNotText(entity, property));
}
