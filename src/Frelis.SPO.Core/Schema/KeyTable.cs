using Frelis.SPO.Abstractions.Migrations;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Sql;

namespace Frelis.SPO.Core.Schema;

/// <summary>The key table <c>spo_keys</c> of protected fields (D-93, card P1.F16.3a): one row per wrapped key.</summary>
/// <remarks>
/// <para>A system table like the counter table: it belongs to no entity, so no query of the application reaches it, has the
/// application's table prefix, and is part of the schema only when the model has a protected property. The stream
/// <see cref="Stream"/>, which FrankenSPO owns, creates it.</para>
/// <para>Columns: the tenant (the empty Guid without tenant mode) and the key id, which together are the primary key; the kind
/// (<c>KeyKind</c>); the owner as text; the id of the key it is wrapped under (the empty Guid for the tenant's root, which is not in
/// the table); the wrapped bytes, NULL once the key is destroyed; the state (<c>KeyState</c>); the creation time; and for a destroyed
/// key the time and the reason. A unique index over the tenant, owner and kind of the active rows keeps one active key per owner
/// and kind.</para>
/// <para>The tenant is an ordinary column, not the model's hidden tenant column: every statement on the table names the tenant itself,
/// and a mode switch has nothing to change. The wrap of a key is bound to its tenant, so a row copied to another tenant is useless.</para>
/// </remarks>
internal static class KeyTable
{
    /// <summary>The table name after the application prefix.</summary>
    public const string Name = "spo_keys";

    /// <summary>The migration stream FrankenSPO owns for this table.</summary>
    public const string Stream = "frankenspo-keys";

    public const string TenantId = "tenant_id";
    public const string KeyId = "key_id";
    public const string Kind = "kind";
    public const string Owner = "owner";
    public const string ParentId = "parent_id";
    public const string Wrapped = "wrapped";
    public const string State = "state";
    public const string Created = "created";
    public const string DestroyedAt = "destroyed_at";
    public const string Reason = "reason";

    /// <summary>The longest owner: an entity id, a colon and a text key of 450 characters, the longest every provider indexes.</summary>
    public const int OwnerLength = 500;

    /// <summary>The longest reason of a destroyed key.</summary>
    public const int ReasonLength = 1000;

    // The state an active key has, as the unique index filters it (KeyState.Active).
    private const long ActiveState = 1;

    /// <summary>The table as the schema model has it, with the application prefix.</summary>
    /// <param name="tablePrefix">The application table prefix, or null.</param>
    /// <param name="formats">The storage formats of the model.</param>
    /// <param name="maxIdentifierLength">The provider's identifier limit, for the index name.</param>
    public static SchemaTable Table(string? tablePrefix, SpoStorageFormats formats, int maxIdentifierLength)
    {
        var name = (tablePrefix ?? string.Empty) + Name;
        string[] indexed = [TenantId, Owner, Kind];
        return new SchemaTable(name,
        [
            new SchemaColumn(TenantId, SpoStorageType.Guid, false, formats.Guid),
            new SchemaColumn(KeyId, SpoStorageType.Guid, false, formats.Guid),
            new SchemaColumn(Kind, SpoStorageType.Int32, false),
            new SchemaColumn(Owner, SpoStorageType.String, false) { MaxLength = OwnerLength },
            new SchemaColumn(ParentId, SpoStorageType.Guid, false, formats.Guid),
            new SchemaColumn(Wrapped, SpoStorageType.Binary, true),
            new SchemaColumn(State, SpoStorageType.Int32, false),
            new SchemaColumn(Created, SpoStorageType.DateTime, false, DateTimeFormat: formats.DateTime),
            new SchemaColumn(DestroyedAt, SpoStorageType.DateTime, true, DateTimeFormat: formats.DateTime),
            new SchemaColumn(Reason, SpoStorageType.String, true) { MaxLength = ReasonLength },
        ], [TenantId, KeyId])
        {
            Indexes =
            [
                new SchemaIndex(SchemaNames.Index(name, indexed, maxIdentifierLength, unique: true), indexed, isUnique: true,
                    SchemaIndexCondition.Equal(State, ActiveState)),
            ],
        };
    }

    /// <summary>The built-in migration that creates the table and its index: version 1 of <see cref="Stream"/>. Its names carry no application prefix (D-56).</summary>
    public static SpoMigrationRegistration Migration(SpoStorageFormats formats, int maxIdentifierLength) =>
        new(Stream, 1, "CreateKeyTable", new Create(formats.Guid, formats.DateTime, maxIdentifierLength), null, false);

    private sealed class Create(SpoGuidFormat guidFormat, SpoDateTimeFormat dateTimeFormat, int maxIdentifierLength) : SpoMigration
    {
        protected override void Up(SpoMigrationBuilder m)
        {
            m.CreateTable(Name,
                [
                    new SpoMigrationColumn(TenantId, SpoStorageType.Guid, false) { Format = guidFormat.ToString() },
                    new SpoMigrationColumn(KeyId, SpoStorageType.Guid, false) { Format = guidFormat.ToString() },
                    new SpoMigrationColumn(Kind, SpoStorageType.Int32, false),
                    new SpoMigrationColumn(Owner, SpoStorageType.String, false) { MaxLength = OwnerLength },
                    new SpoMigrationColumn(ParentId, SpoStorageType.Guid, false) { Format = guidFormat.ToString() },
                    new SpoMigrationColumn(Wrapped, SpoStorageType.Binary, true),
                    new SpoMigrationColumn(State, SpoStorageType.Int32, false),
                    new SpoMigrationColumn(Created, SpoStorageType.DateTime, false) { Format = dateTimeFormat.ToString() },
                    new SpoMigrationColumn(DestroyedAt, SpoStorageType.DateTime, true) { Format = dateTimeFormat.ToString() },
                    new SpoMigrationColumn(Reason, SpoStorageType.String, true) { MaxLength = ReasonLength },
                ],
                [TenantId, KeyId]);
            string[] indexed = [TenantId, Owner, Kind];
            // The name follows the convention for the table, so the migration puts the application prefix into it as into the table's.
            m.CreateUniqueIndex(Name, SchemaNames.Index(Name, indexed, maxIdentifierLength, unique: true), indexed, SchemaIndexCondition.Equal(State, ActiveState));
        }
    }
}
