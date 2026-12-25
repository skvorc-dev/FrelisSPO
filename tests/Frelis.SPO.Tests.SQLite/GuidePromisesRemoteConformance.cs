using Xunit;

namespace Frelis.SPO.Tests.SQLite.Remote;

// Guide promises about soft-deleted targets and company choices through the middle tier (#557). The bulk delete and file block suites have no
// remote wrapper: every test of theirs calls ExecuteDelete or ExecuteInTransaction, which a remote ObjectSpace refuses (site/middle-tier.md).
public sealed class SoftDeletedTargetTests(SqliteRemoteFixture fixture) : Conformance.SoftDeletedTargetTests(fixture), IClassFixture<SqliteRemoteFixture>;
public sealed class NestedCompanyResultTests(SqliteRemoteFixture fixture) : Conformance.NestedCompanyResultTests(fixture), IClassFixture<SqliteRemoteFixture>;
