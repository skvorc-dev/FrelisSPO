using Frelis.SPO.Abstractions.Data;
using Frelis.SPO.Abstractions.Metadata;

namespace Frelis.SPO.Abstractions.Entities;

/// <summary>The full entity base class: the key <see cref="SPOLiteObject{TKey}.Id"/> plus audit times, the user who created, modified and deleted it, soft delete and a row version (D-35, D-110).</summary>
/// <typeparam name="TKey">The key type: <see cref="Guid"/>, <see cref="string"/>, <see cref="int"/> or <see cref="long"/> (SPO0017).</typeparam>
/// <remarks>
/// Its field numbers are reserved from 1000001 up; entity field numbers must stay below 1000000. Its fields take slots 1–11 (D-106).
/// <see cref="CreatedBy"/>, <see cref="ModifiedBy"/> and <see cref="DeletedBy"/> hold the user id of the execution context at save time, or null
/// when it has none; they are text of at most 250 characters (SPO1077). With built-in security (<c>UseSecurity</c>, card P1.F14.2) a
/// <see cref="Guid"/> id column sits next to each of them: <see cref="CreatedById"/>, <see cref="ModifiedById"/> and <see cref="DeletedById"/>.
/// <see cref="Id"/> and every field of this class are filled by FrankenSPO, so their setters are protected (D-125): only the entity's own
/// code may assign them, for example a method that imports existing data; a commit still refuses a system field that was changed
/// this way on a saved object where a save alone sets it (SPO1083). A class that needs a public <c>Id</c> setter derives from
/// <see cref="SPOLiteObject{TKey}"/>.
/// The ObjectSpace fills the audit timestamps and <see cref="Version"/> on save, without marking the object changed. <see cref="Version"/>
/// starts at 1, is incremented by every update and is checked against the stored row (optimistic concurrency, D-31).
/// <see cref="SPOBaseObject"/> is this class with a <see cref="Guid"/> key and stays the default.
/// </remarks>
public abstract class SPOObject<TKey> : SPOLiteObject<TKey>
    where TKey : notnull
{
    private const int CreatedAtSlot = 1;
    private const int ModifiedAtSlot = 2;
    private const int IsDeletedSlot = 3;
    private const int DeletedAtSlot = 4;
    private const int VersionSlot = 5;
    private const int CreatedBySlot = 6;
    private const int ModifiedBySlot = 7;
    private const int DeletedBySlot = 8;
    private const int CreatedByIdSlot = 9;
    private const int ModifiedByIdSlot = 10;
    private const int DeletedByIdSlot = 11;

    private DateTime createdAt;
    private DateTime modifiedAt;
    private bool isDeleted;
    private DateTime? deletedAt;
    private long version;
    private string? createdBy;
    private string? modifiedBy;
    private string? deletedBy;
    // Card P1.F14.2: the three Guid actor ids live in one holder, allocated on the first non-null value, so an object of a model without
    // built-in security pays one reference and nothing more.
    private sealed class ActorIds
    {
        internal Guid? Created;
        internal Guid? Modified;
        internal Guid? Deleted;
    }

    private ActorIds? actorIds;

    private Guid? createdById
    {
        get => actorIds?.Created;
        set { if (value is not null || actorIds is not null) (actorIds ??= new()).Created = value; }
    }

    private Guid? modifiedById
    {
        get => actorIds?.Modified;
        set { if (value is not null || actorIds is not null) (actorIds ??= new()).Modified = value; }
    }

    private Guid? deletedById
    {
        get => actorIds?.Deleted;
        set { if (value is not null || actorIds is not null) (actorIds ??= new()).Deleted = value; }
    }

    /// <summary>Initializes the base part of a new entity.</summary>
    protected SPOObject()
    {
    }

    /// <summary>The primary key. Only the entity's own code may set it (D-125).</summary>
    /// <remarks>
    /// FrankenSPO fills a <see cref="Guid"/> key with a UUIDv7 when the object is created or added. A key the application chooses (a
    /// <see cref="string"/>, <see cref="int"/> or <see cref="long"/> key, or an existing <see cref="Guid"/>) is given to
    /// <c>CreateObject&lt;T&gt;(key)</c> of the ObjectSpace. The setter is protected for the entity's own code, under the rules of
    /// <see cref="SPOLiteObject{TKey}.Id"/> (SPO1072, SPO1073, SPO1078). An entity that needs a public <c>Id</c> setter derives from
    /// <see cref="SPOLiteObject{TKey}"/>.
    /// </remarks>
    public new TKey Id
    {
        get => base.Id;
        protected set => base.Id = value;
    }

    /// <summary>When the object was created (UTC). Set by the ObjectSpace at the insert.</summary>
    /// <remarks>A supplied value is kept at the insert only with <c>KeepSuppliedAuditTimes()</c>. It never changes afterwards: a commit refuses a changed value on a saved object (SPO1083).</remarks>
    [SpoField(1000002)]
    public DateTime CreatedAt
    {
        get => createdAt;
        protected set => SetPropertyValue(CreatedAtSlot, nameof(CreatedAt), ref createdAt, value);
    }

    /// <summary>When the object was last modified (UTC).</summary>
    [SpoField(1000003)]
    public DateTime ModifiedAt
    {
        get => modifiedAt;
        protected set => SetPropertyValue(ModifiedAtSlot, nameof(ModifiedAt), ref modifiedAt, value);
    }

    /// <summary>Whether the object is soft-deleted. Set by the ObjectSpace when a <c>Delete</c> is saved.</summary>
    /// <remarks>
    /// Soft delete goes through <c>Delete</c> only, and there is no restore yet. The setter exists for the framework and for tools: a
    /// commit refuses a value the application changed (SPO1083). Without soft delete the property is not stored and means nothing.
    /// </remarks>
    [SpoField(1000004)]
    public bool IsDeleted
    {
        get => isDeleted;
        protected set => SetPropertyValue(IsDeletedSlot, nameof(IsDeleted), ref isDeleted, value);
    }

    /// <summary>When the object was soft-deleted (UTC), or null. Set by the ObjectSpace when a <c>Delete</c> is saved.</summary>
    /// <remarks>A commit refuses a value the application changed without <c>Delete</c> (SPO1083).</remarks>
    [SpoField(1000005)]
    public DateTime? DeletedAt
    {
        get => deletedAt;
        protected set => SetPropertyValue(DeletedAtSlot, nameof(DeletedAt), ref deletedAt, value);
    }

    /// <summary>Read-only <see cref="DateTimeOffset"/> view of <see cref="CreatedAt"/> with zero UTC offset (D-153, card P1.F15.16).</summary>
    /// <remarks>Not persistent (no column, no field number). Cannot be used in LINQ queries (use <see cref="CreatedAt"/> instead).</remarks>
    public DateTimeOffset CreatedAtOffset => new(DateTime.SpecifyKind(createdAt, DateTimeKind.Utc), TimeSpan.Zero);

    /// <summary>Read-only <see cref="DateTimeOffset"/> view of <see cref="ModifiedAt"/> with zero UTC offset (D-153, card P1.F15.16).</summary>
    /// <remarks>Not persistent (no column, no field number). Cannot be used in LINQ queries (use <see cref="ModifiedAt"/> instead).</remarks>
    public DateTimeOffset ModifiedAtOffset => new(DateTime.SpecifyKind(modifiedAt, DateTimeKind.Utc), TimeSpan.Zero);

    /// <summary>Read-only <see cref="DateTimeOffset"/> view of <see cref="DeletedAt"/> with zero UTC offset, or null (D-153, card P1.F15.16).</summary>
    /// <remarks>Not persistent (no column, no field number). Cannot be used in LINQ queries (use <see cref="DeletedAt"/> instead).</remarks>
    public DateTimeOffset? DeletedAtOffset => deletedAt is { } at ? new DateTimeOffset(DateTime.SpecifyKind(at, DateTimeKind.Utc), TimeSpan.Zero) : null;

    /// <summary>The row version, for conflict detection. Set by the ObjectSpace on save; a value set by the application is overwritten.</summary>
    [SpoField(1000006)]
    public long Version
    {
        get => version;
        protected set => SetPropertyValue(VersionSlot, nameof(Version), ref version, value);
    }

    /// <summary>The user who created the object, or null. Set by the ObjectSpace at the insert from the execution context's user id.</summary>
    /// <remarks>A supplied value is kept at the insert only with <c>KeepSuppliedAuditTimes()</c>. It never changes afterwards: a commit refuses a changed value on a saved object (SPO1083).</remarks>
    [SpoField(1000007)]
    public string? CreatedBy
    {
        get => createdBy;
        protected set => SetPropertyValue(CreatedBySlot, nameof(CreatedBy), ref createdBy, value);
    }

    /// <summary>The user who last modified the object, or null. Set by the ObjectSpace on save from the execution context's user id.</summary>
    [SpoField(1000008)]
    public string? ModifiedBy
    {
        get => modifiedBy;
        protected set => SetPropertyValue(ModifiedBySlot, nameof(ModifiedBy), ref modifiedBy, value);
    }

    /// <summary>The user who soft-deleted the object, or null. Exists only with soft delete.</summary>
    /// <remarks>Set by the ObjectSpace when a <c>Delete</c> is saved. A commit refuses a value the application changed without <c>Delete</c> (SPO1083).</remarks>
    [SpoField(1000009)]
    public string? DeletedBy
    {
        get => deletedBy;
        protected set => SetPropertyValue(DeletedBySlot, nameof(DeletedBy), ref deletedBy, value);
    }

    /// <summary>The Guid key of the user who created the object, or null. Stored only in a model with built-in security (card P1.F14.2, D-88); set by the ObjectSpace from the sealed security context, like <see cref="CreatedBy"/>.</summary>
    /// <remarks>Without built-in security it has no column and stays null. It never changes afterwards: a commit refuses a changed value on a saved object (SPO1083).</remarks>
    [SpoField(1000013)]
    public Guid? CreatedById
    {
        get => createdById;
        protected set
        {
            var current = createdById;
            {
                SetPropertyValue(CreatedByIdSlot, nameof(CreatedById), ref current, value);
                createdById = current;
            }
        }
    }

    /// <summary>The Guid key of the user who last modified the object, or null; see <see cref="CreatedById"/>.</summary>
    [SpoField(1000014)]
    public Guid? ModifiedById
    {
        get => modifiedById;
        protected set
        {
            var current = modifiedById;
            {
                SetPropertyValue(ModifiedByIdSlot, nameof(ModifiedById), ref current, value);
                modifiedById = current;
            }
        }
    }

    /// <summary>The Guid key of the user who soft-deleted the object, or null; see <see cref="CreatedById"/>. Exists only with soft delete.</summary>
    [SpoField(1000015)]
    public Guid? DeletedById
    {
        get => deletedById;
        protected set
        {
            var current = deletedById;
            {
                SetPropertyValue(DeletedByIdSlot, nameof(DeletedById), ref current, value);
                deletedById = current;
            }
        }
    }

    /// <inheritdoc/>
    protected override int SlotOf(string propertyName) => propertyName switch
    {
        nameof(CreatedAt) => CreatedAtSlot,
        nameof(ModifiedAt) => ModifiedAtSlot,
        nameof(IsDeleted) => IsDeletedSlot,
        nameof(DeletedAt) => DeletedAtSlot,
        nameof(Version) => VersionSlot,
        nameof(CreatedBy) => CreatedBySlot,
        nameof(ModifiedBy) => ModifiedBySlot,
        nameof(DeletedBy) => DeletedBySlot,
        nameof(CreatedById) => CreatedByIdSlot,
        nameof(ModifiedById) => ModifiedByIdSlot,
        nameof(DeletedById) => DeletedByIdSlot,
        _ => base.SlotOf(propertyName),
    };

    /// <inheritdoc/>
    protected override void ReadBase(ISpoRowReader reader)
    {
        base.ReadBase(reader);
        // The system path: reading sets no change bit (D-106).
        if (reader.IsPresent(CreatedAtSlot))
            createdAt = reader.GetDateTime(CreatedAtSlot);
        if (reader.IsPresent(ModifiedAtSlot))
            modifiedAt = reader.GetDateTime(ModifiedAtSlot);
        if (reader.IsPresent(IsDeletedSlot))
            isDeleted = reader.GetBoolean(IsDeletedSlot);
        if (reader.IsPresent(DeletedAtSlot))
            deletedAt = reader.IsNull(DeletedAtSlot) ? null : reader.GetDateTime(DeletedAtSlot);
        if (reader.IsPresent(VersionSlot))
            version = reader.GetInt64(VersionSlot);
        if (reader.IsPresent(CreatedBySlot))
            createdBy = reader.IsNull(CreatedBySlot) ? null : reader.GetString(CreatedBySlot);
        if (reader.IsPresent(ModifiedBySlot))
            modifiedBy = reader.IsNull(ModifiedBySlot) ? null : reader.GetString(ModifiedBySlot);
        if (reader.IsPresent(DeletedBySlot))
            deletedBy = reader.IsNull(DeletedBySlot) ? null : reader.GetString(DeletedBySlot);
        if (reader.IsPresent(CreatedByIdSlot))
            createdById = reader.IsNull(CreatedByIdSlot) ? null : reader.GetGuid(CreatedByIdSlot);
        if (reader.IsPresent(ModifiedByIdSlot))
            modifiedById = reader.IsNull(ModifiedByIdSlot) ? null : reader.GetGuid(ModifiedByIdSlot);
        if (reader.IsPresent(DeletedByIdSlot))
            deletedById = reader.IsNull(DeletedByIdSlot) ? null : reader.GetGuid(DeletedByIdSlot);
    }

    /// <inheritdoc/>
    protected override void WriteBase(ISpoRowWriter writer, bool changedOnly)
    {
        base.WriteBase(writer, changedOnly);
        if (IsSlotWritten(CreatedAtSlot, changedOnly))
            writer.WriteDateTime(CreatedAtSlot, createdAt);
        if (IsSlotWritten(ModifiedAtSlot, changedOnly))
            writer.WriteDateTime(ModifiedAtSlot, modifiedAt);
        if (IsSlotWritten(IsDeletedSlot, changedOnly))
            writer.WriteBoolean(IsDeletedSlot, isDeleted);
        if (IsSlotWritten(DeletedAtSlot, changedOnly))
        {
            if (deletedAt is { } at)
                writer.WriteDateTime(DeletedAtSlot, at);
            else
                writer.WriteNull(DeletedAtSlot);
        }
        if (IsSlotWritten(VersionSlot, changedOnly))
            writer.WriteInt64(VersionSlot, version);
        WriteText(writer, CreatedBySlot, createdBy, changedOnly);
        WriteText(writer, ModifiedBySlot, modifiedBy, changedOnly);
        WriteText(writer, DeletedBySlot, deletedBy, changedOnly);
        WriteId(writer, CreatedByIdSlot, createdById, changedOnly);
        WriteId(writer, ModifiedByIdSlot, modifiedById, changedOnly);
        WriteId(writer, DeletedByIdSlot, deletedById, changedOnly);
    }

    private void WriteId(ISpoRowWriter writer, int slot, Guid? value, bool changedOnly)
    {
        if (!IsSlotWritten(slot, changedOnly))
            return;
        if (value is { } id)
            writer.WriteGuid(slot, id);
        else
            writer.WriteNull(slot);
    }

    private void WriteText(ISpoRowWriter writer, int slot, string? value, bool changedOnly)
    {
        if (!IsSlotWritten(slot, changedOnly))
            return;
        if (value is null)
            writer.WriteNull(slot);
        else
            writer.WriteString(slot, value);
    }

    internal override bool SpoHasSystemFields => true;

    // The comparison of D-45: ticks and kind.
    private static bool SameTime(DateTime a, DateTime b) => a.Ticks == b.Ticks && a.Kind == b.Kind;

    private static bool SameTime(DateTime? a, DateTime? b) => a.HasValue == b.HasValue && (!a.HasValue || SameTime(a.GetValueOrDefault(), b.GetValueOrDefault()));

    internal override DateTime SystemCreatedAt
    {
        get => createdAt;
        set
        {
            if (!SameTime(createdAt, value))
                SpoNoteSystemWrite(CreatedAtSlot);
            createdAt = value;
        }
    }

    internal override DateTime SystemModifiedAt
    {
        get => modifiedAt;
        set
        {
            if (!SameTime(modifiedAt, value))
                SpoNoteSystemWrite(ModifiedAtSlot);
            modifiedAt = value;
        }
    }

    internal override bool SystemIsDeleted
    {
        get => isDeleted;
        set
        {
            if (isDeleted != value)
                SpoNoteSystemWrite(IsDeletedSlot);
            isDeleted = value;
        }
    }

    internal override DateTime? SystemDeletedAt
    {
        get => deletedAt;
        set
        {
            if (!SameTime(deletedAt, value))
                SpoNoteSystemWrite(DeletedAtSlot);
            deletedAt = value;
        }
    }

    internal override string? SystemCreatedBy
    {
        get => createdBy;
        set
        {
            if (!string.Equals(createdBy, value, StringComparison.Ordinal))
                SpoNoteSystemWrite(CreatedBySlot);
            createdBy = value;
        }
    }

    internal override string? SystemModifiedBy
    {
        get => modifiedBy;
        set
        {
            if (!string.Equals(modifiedBy, value, StringComparison.Ordinal))
                SpoNoteSystemWrite(ModifiedBySlot);
            modifiedBy = value;
        }
    }

    internal override string? SystemDeletedBy
    {
        get => deletedBy;
        set
        {
            if (!string.Equals(deletedBy, value, StringComparison.Ordinal))
                SpoNoteSystemWrite(DeletedBySlot);
            deletedBy = value;
        }
    }

    internal override Guid? SystemCreatedById
    {
        get => createdById;
        set
        {
            if (createdById != value)
                SpoNoteSystemWrite(CreatedByIdSlot);
            createdById = value;
        }
    }

    internal override Guid? SystemModifiedById
    {
        get => modifiedById;
        set
        {
            if (modifiedById != value)
                SpoNoteSystemWrite(ModifiedByIdSlot);
            modifiedById = value;
        }
    }

    internal override Guid? SystemDeletedById
    {
        get => deletedById;
        set
        {
            if (deletedById != value)
                SpoNoteSystemWrite(DeletedByIdSlot);
            deletedById = value;
        }
    }

    internal override long SystemVersion
    {
        get => version;
        set
        {
            if (version != value)
                SpoNoteSystemWrite(VersionSlot);
            version = value;
        }
    }
}
