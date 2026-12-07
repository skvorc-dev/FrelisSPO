using Xunit;

namespace Frelis.SPO.Tests.SqlServer.Remote;

// Card P1.F26.12b on SQL Server (skipped without a server, as every SQL Server test): the barrier test of a held commit against outcome.
public sealed class RemoteBarrierTests(SqlServerFixture fixture) : global::Frelis.SPO.Tests.Remote.RemoteBarrierTests(fixture), IClassFixture<SqlServerFixture>;

// The isolation rows of the remote tier, two tenants × two companies over the wire.
public sealed class RemoteIsolationTests(SqlServerRemoteFixture fixture) : global::Frelis.SPO.Tests.Remote.RemoteIsolationTests(fixture), IClassFixture<SqlServerRemoteFixture>;

// The hostile injection set over the wire.
public sealed class RemoteHostileTests(SqlServerRemoteFixture fixture) : global::Frelis.SPO.Tests.Remote.RemoteHostileTests(fixture), IClassFixture<SqlServerRemoteFixture>;

// Allowlist cascades over the wire.
public sealed class RemoteAllowlistCascadeTests(SqlServerRemoteFixture fixture) : global::Frelis.SPO.Tests.Remote.RemoteAllowlistCascadeTests(fixture), IClassFixture<SqlServerRemoteFixture>;

// The write filter decides over the wire as strictly as locally (card P1.F26.24).
public sealed class RemoteWriteFilterTests(SqlServerRemoteFixture fixture) : global::Frelis.SPO.Tests.Remote.RemoteWriteFilterTests(fixture), IClassFixture<SqlServerRemoteFixture>;

// An uncertain server commit is settled with outcome, and supplied audit values are refused (card P1.F26.24b).
public sealed class RemoteCommitOutcomeTests(SqlServerRemoteFixture fixture) : global::Frelis.SPO.Tests.Remote.RemoteCommitOutcomeTests(fixture), IClassFixture<SqlServerRemoteFixture>;

// Server hooks, a failure inside the server's commit and Cancel() over the wire (card P1.F26.24b).
public sealed class RemoteServerHookTests(SqlServerRemoteFixture fixture) : global::Frelis.SPO.Tests.Remote.RemoteServerHookTests(fixture), IClassFixture<SqlServerRemoteFixture>;

// The middle tier seals mapped identities through the security service over the wire (card P1.F14.15).
[Collection(SchemaChangeCollection.Name)]
public sealed class RemoteSecurityTests(SqlServerFixture fixture) : global::Frelis.SPO.Tests.Remote.RemoteSecurityTests(fixture), IClassFixture<SqlServerFixture>;
