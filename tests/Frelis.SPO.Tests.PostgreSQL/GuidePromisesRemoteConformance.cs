using Xunit;

namespace Frelis.SPO.Tests.PostgreSQL.Remote;

// Guide promises about soft-deleted targets and company choices through the middle tier (#557). The bulk delete and file block suites have no
// remote wrapper: every test of theirs calls ExecuteDelete or ExecuteInTransaction, which a remote ObjectSpace refuses (site/middle-tier.md).
public sealed class SoftDeletedTargetTests(PostgreSqlRemoteFixture fixture) : Conformance.SoftDeletedTargetTests(fixture), IClassFixture<PostgreSqlRemoteFixture>;
public sealed class NestedCompanyResultTests(PostgreSqlRemoteFixture fixture) : Conformance.NestedCompanyResultTests(fixture), IClassFixture<PostgreSqlRemoteFixture>;
