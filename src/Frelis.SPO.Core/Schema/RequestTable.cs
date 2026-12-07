using Frelis.SPO.Abstractions.Migrations;
using Frelis.SPO.Abstractions.Schema;

namespace Frelis.SPO.Core.Schema;

/// <summary>The request log <c>spo_requests</c> of a middle-tier server (D-164 (4), cards P1.F26.9 and P1.F26.11): one marker per committed, voided or
/// action request id.</summary>
/// <remarks>
/// <para>A system table like the counter table: it belongs to no entity, has the application's table prefix like the migration history table, and
/// is part of the schema only when the model opts in (the internal <c>SpoModelBuilder.UseRemoteRequestLog</c>, called by the middle-tier package).
/// The stream <see cref="Stream"/>, which FrankenSPO owns, creates it; the application writes no migration for it.</para>
/// <para>Columns: the tenant (the empty Guid without tenant mode), the user id and the request id, which together are the primary key; the state
/// (<see cref="Committed"/>, <see cref="Void"/> or <see cref="Action"/>); the SHA-256 of the request body (null for a void marker); the creation time
/// in UTC; the accepted entries of a commit as JSON: index, entity id, key, operation and whether anything was written (no field value is stored);
/// and, for a named server action (card P1.F26.11), the action's name and its serialized result, which the server keeps for the retention time to
/// answer a repeat. A result is the application's own DTO: the documentation tells applications to put no secret in one.</para>
/// <para>The tenant is an ordinary column, not the model's hidden tenant column: rows are read and written by key only, never through the row scope.</para>
/// </remarks>
internal static class RequestTable
{
    /// <summary>The table name after the application prefix.</summary>
    public const string Name = "spo_requests";

    /// <summary>The migration stream FrankenSPO owns for this table.</summary>
    public const string Stream = "spo.middletier";

    public const string TenantId = "tenant_id";
    public const string UserId = "user_id";
    public const string RequestId = "request_id";
    public const string State = "state";
    public const string BodyHash = "body_hash";
    public const string Created = "created";
    public const string Accepted = "accepted";
    public const string ActionName = "action_name";
    public const string ActionResult = "action_result";

    /// <summary>The state of a committed request.</summary>
    public const int Committed = 0;

    /// <summary>The state of a request id voided by <c>outcome</c> before any commit with it: a late commit fails on the key.</summary>
    public const int Void = 1;

    /// <summary>The state of a named server action that committed (card P1.F26.11): the marker holds its name and its serialized result.</summary>
    public const int Action = 2;

    /// <summary>The length of the action name column: action names are at most 64 characters (<c>^[A-Za-z][A-Za-z0-9_.-]{0,63}$</c>).</summary>
    public const int ActionNameLength = 64;

    /// <summary>The length of the user column: the lowercase hex SHA-256 of the identity's user id.</summary>
    public const int UserIdLength = 64;

    private const int HashLength = 64;

    /// <summary>The table as the schema model has it, with the application prefix.</summary>
    public static SchemaTable Table(string? tablePrefix, SpoStorageFormats formats) =>
        new((tablePrefix ?? string.Empty) + Name,
        [
            new SchemaColumn(TenantId, SpoStorageType.Guid, false, formats.Guid),
            new SchemaColumn(UserId, SpoStorageType.String, false) { MaxLength = UserIdLength },
            new SchemaColumn(RequestId, SpoStorageType.Guid, false, formats.Guid),
            new SchemaColumn(State, SpoStorageType.Int32, false),
            new SchemaColumn(BodyHash, SpoStorageType.String, true) { MaxLength = HashLength },
            new SchemaColumn(Created, SpoStorageType.DateTime, false, DateTimeFormat: formats.DateTime),
            new SchemaColumn(Accepted, SpoStorageType.String, true),
            new SchemaColumn(ActionName, SpoStorageType.String, true) { MaxLength = ActionNameLength },
            new SchemaColumn(ActionResult, SpoStorageType.String, true),
        ], [TenantId, UserId, RequestId]);

    /// <summary>The built-in migration that creates the table: version 1 of <see cref="Stream"/>. Its names carry no application prefix (D-56).</summary>
    public static SpoMigrationRegistration Migration(SpoStorageFormats formats) =>
        new(Stream, 1, "CreateRequestTable", new Create(formats.Guid, formats.DateTime), null, false);

    private sealed class Create(SpoGuidFormat guidFormat, SpoDateTimeFormat dateTimeFormat) : SpoMigration
    {
        protected override void Up(SpoMigrationBuilder m) => m.CreateTable(Name,
            [
                new SpoMigrationColumn(TenantId, SpoStorageType.Guid, false) { Format = guidFormat.ToString() },
                new SpoMigrationColumn(UserId, SpoStorageType.String, false) { MaxLength = UserIdLength },
                new SpoMigrationColumn(RequestId, SpoStorageType.Guid, false) { Format = guidFormat.ToString() },
                new SpoMigrationColumn(State, SpoStorageType.Int32, false),
                new SpoMigrationColumn(BodyHash, SpoStorageType.String, true) { MaxLength = HashLength },
                new SpoMigrationColumn(Created, SpoStorageType.DateTime, false) { Format = dateTimeFormat.ToString() },
                new SpoMigrationColumn(Accepted, SpoStorageType.String, true),
                new SpoMigrationColumn(ActionName, SpoStorageType.String, true) { MaxLength = ActionNameLength },
                new SpoMigrationColumn(ActionResult, SpoStorageType.String, true),
            ],
            [TenantId, UserId, RequestId]);
    }
}
