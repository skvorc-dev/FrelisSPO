using Xunit;

namespace Frelis.SPO.Tests.SQLite.Remote;

// Card P1.F26.12b on SQLite: the barrier test of a held commit against outcome on a real file database.
public sealed class RemoteBarrierTests(SqliteFixture fixture) : global::Frelis.SPO.Tests.Remote.RemoteBarrierTests(fixture), IClassFixture<SqliteFixture>;

// The isolation rows of the remote tier, two tenants × two companies over the wire.
public sealed class RemoteIsolationTests(SqliteRemoteFixture fixture) : global::Frelis.SPO.Tests.Remote.RemoteIsolationTests(fixture), IClassFixture<SqliteRemoteFixture>;

// The hostile injection set over the wire.
public sealed class RemoteHostileTests(SqliteRemoteFixture fixture) : global::Frelis.SPO.Tests.Remote.RemoteHostileTests(fixture), IClassFixture<SqliteRemoteFixture>;

// Allowlist cascades over the wire.
public sealed class RemoteAllowlistCascadeTests(SqliteRemoteFixture fixture) : global::Frelis.SPO.Tests.Remote.RemoteAllowlistCascadeTests(fixture), IClassFixture<SqliteRemoteFixture>;

// The write filter decides over the wire as strictly as locally (card P1.F26.24).
public sealed class RemoteWriteFilterTests(SqliteRemoteFixture fixture) : global::Frelis.SPO.Tests.Remote.RemoteWriteFilterTests(fixture), IClassFixture<SqliteRemoteFixture>;

// The read audit records the same scoped reads through the middle tier as locally.
public sealed class RemoteAuditReadTests(SqliteRemoteFixture fixture) : global::Frelis.SPO.Tests.Remote.RemoteAuditReadTests(fixture), IClassFixture<SqliteRemoteFixture>;

// An uncertain server commit is settled with outcome, and supplied audit values are refused (card P1.F26.24b).
public sealed class RemoteCommitOutcomeTests(SqliteRemoteFixture fixture) : global::Frelis.SPO.Tests.Remote.RemoteCommitOutcomeTests(fixture), IClassFixture<SqliteRemoteFixture>;

// Server hooks, a failure inside the server's commit and Cancel() over the wire (card P1.F26.24b).
public sealed class RemoteServerHookTests(SqliteRemoteFixture fixture) : global::Frelis.SPO.Tests.Remote.RemoteServerHookTests(fixture), IClassFixture<SqliteRemoteFixture>;

// The middle tier seals mapped identities through the security service over the wire (card P1.F14.15).
public sealed class RemoteSecurityTests(SqliteFixture fixture) : global::Frelis.SPO.Tests.Remote.RemoteSecurityTests(fixture), IClassFixture<SqliteFixture>;

// The provider's error text stays on the server (card P1.INNER). SQLite enforces no text length, so the truncation case has nothing to run.
public sealed class RemoteProviderErrorTests(SqliteRemoteFixture fixture) : global::Frelis.SPO.Tests.Remote.RemoteProviderErrorTests(fixture), IClassFixture<SqliteRemoteFixture>
{
    protected override IReadOnlyList<string> FailingTriggerSql(string sentinel) =>
        [$"CREATE TRIGGER re_boom BEFORE INSERT ON \"ReItem\" BEGIN SELECT RAISE(ABORT, '{sentinel}'); END"];
}

// The link write audit uses the actual company of the pair, also on the remote commit route.
public sealed class CompanyLinkAuditTests(SqliteRemoteFixture fixture) : global::Frelis.SPO.Tests.Remote.CompanyLinkAuditTests(fixture), IClassFixture<SqliteRemoteFixture>;

// What a delete blocked by referrers tells a remote client (card DOCS.PROOF3).
public sealed class RemoteReferrerDisclosureTests(SqliteRemoteFixture fixture) : global::Frelis.SPO.Tests.Remote.RemoteReferrerDisclosureTests(fixture), IClassFixture<SqliteRemoteFixture>;
