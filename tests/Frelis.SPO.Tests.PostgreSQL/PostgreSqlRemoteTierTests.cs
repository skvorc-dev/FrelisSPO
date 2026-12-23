using Xunit;

namespace Frelis.SPO.Tests.PostgreSQL.Remote;

// Card P1.F26.12b on PostgreSQL (skipped without a server, as every PostgreSQL test): the barrier test of a held commit against outcome.
public sealed class RemoteBarrierTests(PostgreSqlFixture fixture) : global::Frelis.SPO.Tests.Remote.RemoteBarrierTests(fixture), IClassFixture<PostgreSqlFixture>;

// The isolation rows of the remote tier, two tenants × two companies over the wire.
public sealed class RemoteIsolationTests(PostgreSqlRemoteFixture fixture) : global::Frelis.SPO.Tests.Remote.RemoteIsolationTests(fixture), IClassFixture<PostgreSqlRemoteFixture>;

// The hostile injection set over the wire.
public sealed class RemoteHostileTests(PostgreSqlRemoteFixture fixture) : global::Frelis.SPO.Tests.Remote.RemoteHostileTests(fixture), IClassFixture<PostgreSqlRemoteFixture>;

// Allowlist cascades over the wire.
public sealed class RemoteAllowlistCascadeTests(PostgreSqlRemoteFixture fixture) : global::Frelis.SPO.Tests.Remote.RemoteAllowlistCascadeTests(fixture), IClassFixture<PostgreSqlRemoteFixture>;

// The write filter decides over the wire as strictly as locally (card P1.F26.24).
public sealed class RemoteWriteFilterTests(PostgreSqlRemoteFixture fixture) : global::Frelis.SPO.Tests.Remote.RemoteWriteFilterTests(fixture), IClassFixture<PostgreSqlRemoteFixture>;

// The read audit records the same scoped reads through the middle tier as locally.
public sealed class RemoteAuditReadTests(PostgreSqlRemoteFixture fixture) : global::Frelis.SPO.Tests.Remote.RemoteAuditReadTests(fixture), IClassFixture<PostgreSqlRemoteFixture>;

// An uncertain server commit is settled with outcome, and supplied audit values are refused (card P1.F26.24b).
public sealed class RemoteCommitOutcomeTests(PostgreSqlRemoteFixture fixture) : global::Frelis.SPO.Tests.Remote.RemoteCommitOutcomeTests(fixture), IClassFixture<PostgreSqlRemoteFixture>;

// Server hooks, a failure inside the server's commit and Cancel() over the wire (card P1.F26.24b).
public sealed class RemoteServerHookTests(PostgreSqlRemoteFixture fixture) : global::Frelis.SPO.Tests.Remote.RemoteServerHookTests(fixture), IClassFixture<PostgreSqlRemoteFixture>;

// The middle tier seals mapped identities through the security service over the wire (card P1.F14.15).
public sealed class RemoteSecurityTests(PostgreSqlFixture fixture) : global::Frelis.SPO.Tests.Remote.RemoteSecurityTests(fixture), IClassFixture<PostgreSqlFixture>;

// The provider's error text stays on the server (card P1.INNER).
public sealed class RemoteProviderErrorTests(PostgreSqlRemoteFixture fixture) : global::Frelis.SPO.Tests.Remote.RemoteProviderErrorTests(fixture), IClassFixture<PostgreSqlRemoteFixture>
{
    protected override string ShortenNoteSql => "ALTER TABLE \"ReItem\" ALTER COLUMN \"Note\" TYPE varchar(10)";

    protected override IReadOnlyList<string> FailingTriggerSql(string sentinel) =>
    [
        "CREATE FUNCTION re_boom() RETURNS trigger LANGUAGE plpgsql AS $$ BEGIN RAISE EXCEPTION 'refused value %', NEW.\"Note\"; END $$",
        "CREATE TRIGGER re_boom BEFORE INSERT ON \"ReItem\" FOR EACH ROW EXECUTE FUNCTION re_boom()",
    ];
}

// The link write audit uses the actual company of the pair, also on the remote commit route.
public sealed class CompanyLinkAuditTests(PostgreSqlRemoteFixture fixture) : global::Frelis.SPO.Tests.Remote.CompanyLinkAuditTests(fixture), IClassFixture<PostgreSqlRemoteFixture>;

// What a delete blocked by referrers tells a remote client (card DOCS.PROOF3).
public sealed class RemoteReferrerDisclosureTests(PostgreSqlRemoteFixture fixture) : global::Frelis.SPO.Tests.Remote.RemoteReferrerDisclosureTests(fixture), IClassFixture<PostgreSqlRemoteFixture>;
