using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Providers;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Protection;

namespace Frelis.SPO.Core.PersonalData;

/// <summary>Effective retention period and where it came from (card P1.F17.3b).</summary>
internal sealed record RetentionInfo(string Period, string Source);

/// <summary>Resolved subject lifecycle state for an export (card P1.F17.3b).</summary>
internal sealed record SubjectStateInfo(string Value, DateTimeOffset? At);

/// <summary>Seam for resolving a field's effective retention period; backed by attribute defaults until P1.F17.2 policy rows land.</summary>
internal interface IRetentionSource
{
    RetentionInfo? Resolve(PropertyMetadata property);
}

/// <summary>Default retention source reading <see cref="ProtectionMetadata.Retention"/> with source <c>"attribute"</c>.</summary>
internal sealed class AttributeRetentionSource : IRetentionSource
{
    public static readonly AttributeRetentionSource Instance = new();

    private AttributeRetentionSource() { }

    public RetentionInfo? Resolve(PropertyMetadata property) =>
        property.Protection?.Retention is { } period ? new RetentionInfo(period.ToString(), "attribute") : null;
}

/// <summary>Seam for resolving a data subject's state; backed by snapshot owner-key tombstones until P1.F17.2 subject state rows land.</summary>
internal interface ISubjectStateSource
{
    SubjectStateInfo Resolve(SubjectSet set);
}

/// <summary>Default subject state source: <c>"erased"</c> when every snapshot person key of the subject is destroyed, otherwise <c>"active"</c>.</summary>
internal sealed class KeyTombstoneSubjectStateSource : ISubjectStateSource
{
    public static readonly KeyTombstoneSubjectStateSource Instance = new();

    private KeyTombstoneSubjectStateSource() { }

    public SubjectStateInfo Resolve(SubjectSet set)
    {
        var hasLivePersonKey = false;
        var hasDestroyedPersonKey = false;
        DateTime? latestDestroyed = null;

        foreach (var key in set.OwnerKeys)
        {
            if (key.Kind != KeyKind.Person)
                continue;
            if (key.State == KeyState.Destroyed)
            {
                hasDestroyedPersonKey = true;
                if (key.DestroyedAt is { } at && (latestDestroyed is null || at > latestDestroyed.Value))
                    latestDestroyed = at;
            }
            else
            {
                hasLivePersonKey = true;
            }
        }

        if (hasDestroyedPersonKey && !hasLivePersonKey)
        {
            DateTimeOffset? at = latestDestroyed is { } dt
                ? new DateTimeOffset(DateTime.SpecifyKind(dt, DateTimeKind.Utc))
                : null;
            return new SubjectStateInfo("erased", at);
        }

        return new SubjectStateInfo("active", null);
    }
}

/// <summary>Seam for recording an export audit entry inside the snapshot transaction; no-op until F15 audit wiring lands (P1.F17.3c).</summary>
internal interface IExportAuditSink
{
    ValueTask RecordExportAsync(
        bool async,
        ISpoConnection connection,
        ISpoTransaction transaction,
        EntityInfo subject,
        SpoKeyValue key,
        string? reason,
        int rowCount,
        int linkCount,
        int referenceCount,
        CancellationToken cancellationToken);
}

/// <summary>Default no-op export audit sink.</summary>
internal sealed class NoOpExportAuditSink : IExportAuditSink
{
    public static readonly NoOpExportAuditSink Instance = new();

    private NoOpExportAuditSink() { }

    public ValueTask RecordExportAsync(
        bool async,
        ISpoConnection connection,
        ISpoTransaction transaction,
        EntityInfo subject,
        SpoKeyValue key,
        string? reason,
        int rowCount,
        int linkCount,
        int referenceCount,
        CancellationToken cancellationToken) => ValueTask.CompletedTask;
}
