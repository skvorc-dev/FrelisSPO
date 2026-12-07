namespace Frelis.SPO.Abstractions.Entities;

/// <summary>One rejection a saving or deleting hook raised through its context: the object and the application's code and message (D-78).</summary>
/// <remarks>
/// Only the framework creates it; a rejected commit lists every rejection of the pass that rejected it. The code and the message are the
/// application's own strings: FrankenSPO neither interprets nor translates them. Experimental (D-64).
/// </remarks>
public sealed class SpoRejection
{
    internal SpoRejection(SPOLiteObject entity, string entityName, SpoKeyValue key, string code, string message, string? propertyName = null)
    {
        PropertyName = propertyName;
        Entity = entity;
        EntityName = entityName;
        Key = key;
        Code = code;
        Message = message;
    }

    /// <summary>The object whose hook rejected the commit.</summary>
    public SPOLiteObject Entity { get; }

    /// <summary>The name of the object's entity type.</summary>
    public string EntityName { get; }

    /// <summary>The key the object is tracked with.</summary>
    public SpoKeyValue Key { get; }

    /// <summary>The application's code for the rejection: the stable key an application localizes its text by.</summary>
    public string Code { get; }

    /// <summary>The persistent property the rejection is about, so a form can show it at the field; null when it is about the whole object.</summary>
    /// <remarks>Experimental (D-64, D-79).</remarks>
    public string? PropertyName { get; }

    /// <summary>The application's message for the rejection.</summary>
    public string Message { get; }
}
