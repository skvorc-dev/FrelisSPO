using Frelis.SPO.Abstractions.ObjectSpace;

namespace Frelis.SPO.Abstractions.Exceptions;

/// <summary>
/// Structured explanation of why a security write gate denied a change (D-88, D-89, card P1.F14.7; experimental, D-64).
/// </summary>
/// <remarks>
/// Names the operation, entity class, row key, deciding field (when a protected field decided), company, considered role names,
/// unknown role names (in external mode), and stable reason code. Never holds property values of the denied object.
/// </remarks>
public sealed class SpoDenialExplanation
{
    internal SpoDenialExplanation(
        SpoWriteOperation operation,
        string entity,
        string? key,
        string? field,
        Guid? companyId,
        IReadOnlyList<string> consideredRoles,
        IReadOnlyList<string> unknownRoles,
        string reasonCode,
        string summary)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(entity);
        ArgumentNullException.ThrowIfNull(consideredRoles);
        ArgumentNullException.ThrowIfNull(unknownRoles);
        ArgumentException.ThrowIfNullOrWhiteSpace(reasonCode);
        ArgumentException.ThrowIfNullOrWhiteSpace(summary);
        Operation = operation;
        Entity = entity;
        Key = key;
        Field = field;
        CompanyId = companyId;
        ConsideredRoles = consideredRoles;
        UnknownRoles = unknownRoles;
        ReasonCode = reasonCode;
        Summary = summary;
    }

    /// <summary>What the commit was about to do to the object.</summary>
    public SpoWriteOperation Operation { get; }

    /// <summary>The entity class name.</summary>
    public string Entity { get; }

    /// <summary>The key of the row as text, or null when no key applies. Never a non-key property value.</summary>
    public string? Key { get; }

    /// <summary>The CLR name of the field that decided the denial, or null when no field decided.</summary>
    public string? Field { get; }

    /// <summary>The company whose permission set decided the denial, or null without company mode.</summary>
    public Guid? CompanyId { get; }

    /// <summary>The matched role names (sorted ordinally) that were considered for the deciding company.</summary>
    public IReadOnlyList<string> ConsideredRoles { get; }

    /// <summary>In external mode, the supplied role names that matched no role of the tenant (names only, sorted ordinally); empty in built-in mode.</summary>
    public IReadOnlyList<string> UnknownRoles { get; }

    /// <summary>The stable reason code explaining why none of the roles granted the operation.</summary>
    public string ReasonCode { get; }

    /// <summary>Human-readable summary of the denial, naming metadata and role names only, never property values.</summary>
    public string Summary { get; }

    /// <inheritdoc />
    public override string ToString() => Summary;
}
