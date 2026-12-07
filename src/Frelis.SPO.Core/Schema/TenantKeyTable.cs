using Frelis.SPO.Abstractions.Migrations;
using Frelis.SPO.Abstractions.Schema;

namespace Frelis.SPO.Core.Schema;

/// <summary>The table <c>spo_tenant_keys</c> of protected fields (D-93, card P1.F16.3c): the version counter of a tenant's keys and, when the application chose the database option, its root key.</summary>
/// <remarks>
/// <para>A system table like the key table: it belongs to no entity, has the application's table prefix, and is part of the schema only
/// when the model has a protected property. The stream <see cref="Stream"/>, which FrankenSPO owns, creates it.</para>
/// <para>One row per tenant (the empty Guid without tenant mode). <c>keys_version</c> is raised by every change that makes a cached key
/// wrong (destroying, replacing); an application instance reads it at most once per interval and drops its cached keys when it
/// changed. <c>root_form</c> says what <c>root_key</c> holds: 0 nothing (the provider is elsewhere), 1 the root as it is, 2 the root
/// wrapped under the server key (<c>KeyWrap</c>). The tenant is an ordinary column, as in the key table.</para>
/// </remarks>
internal static class TenantKeyTable
{
    /// <summary>The table name after the application prefix.</summary>
    public const string Name = "spo_tenant_keys";

    /// <summary>The migration stream FrankenSPO owns for this table.</summary>
    public const string Stream = "frankenspo-tenant-keys";

    public const string TenantId = "tenant_id";
    public const string RootForm = "root_form";
    public const string RootKey = "root_key";
    public const string KeysVersion = "keys_version";
    public const string Created = "created";

    /// <summary>The row has no root key: the provider is elsewhere.</summary>
    public const int NoRoot = 0;

    /// <summary>The root key is stored as it is: a copy of the database reveals the data.</summary>
    public const int PlainRoot = 1;

    /// <summary>The root key is stored wrapped under the server key.</summary>
    public const int WrappedRoot = 2;

    /// <summary>The table as the schema model has it, with the application prefix.</summary>
    /// <param name="tablePrefix">The application table prefix, or null.</param>
    /// <param name="formats">The storage formats of the model.</param>
    public static SchemaTable Table(string? tablePrefix, SpoStorageFormats formats) => new((tablePrefix ?? string.Empty) + Name,
    [
        new SchemaColumn(TenantId, SpoStorageType.Guid, false, formats.Guid),
        new SchemaColumn(RootForm, SpoStorageType.Int32, false),
        new SchemaColumn(RootKey, SpoStorageType.Binary, true),
        new SchemaColumn(KeysVersion, SpoStorageType.Int64, false),
        new SchemaColumn(Created, SpoStorageType.DateTime, false, DateTimeFormat: formats.DateTime),
    ], [TenantId]);

    /// <summary>The built-in migration that creates the table: version 1 of <see cref="Stream"/>. Its name carries no application prefix (D-56).</summary>
    public static SpoMigrationRegistration Migration(SpoStorageFormats formats) =>
        new(Stream, 1, "CreateTenantKeyTable", new Create(formats.Guid, formats.DateTime), null, false);

    private sealed class Create(SpoGuidFormat guidFormat, SpoDateTimeFormat dateTimeFormat) : SpoMigration
    {
        protected override void Up(SpoMigrationBuilder m) => m.CreateTable(Name,
            [
                new SpoMigrationColumn(TenantId, SpoStorageType.Guid, false) { Format = guidFormat.ToString() },
                new SpoMigrationColumn(RootForm, SpoStorageType.Int32, false),
                new SpoMigrationColumn(RootKey, SpoStorageType.Binary, true),
                new SpoMigrationColumn(KeysVersion, SpoStorageType.Int64, false),
                new SpoMigrationColumn(Created, SpoStorageType.DateTime, false) { Format = dateTimeFormat.ToString() },
            ],
            [TenantId]);
    }
}
