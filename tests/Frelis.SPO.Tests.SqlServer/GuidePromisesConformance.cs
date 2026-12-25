using Xunit;

namespace Frelis.SPO.Tests.SqlServer;

// Guide promises about bulk deletes, file content in blocks, soft-deleted targets and company choices (#557).
public sealed class HierarchyOwnedBulkTests(SqlServerFixture fixture) : Conformance.HierarchyOwnedBulkTests(fixture), IClassFixture<SqlServerFixture>;
public sealed class DatabaseFileBlockTests(SqlServerFixture fixture) : Conformance.DatabaseFileBlockTests(fixture), IClassFixture<SqlServerFixture>;
public sealed class SoftDeletedTargetTests(SqlServerFixture fixture) : Conformance.SoftDeletedTargetTests(fixture), IClassFixture<SqlServerFixture>;
public sealed class NestedCompanyResultTests(SqlServerFixture fixture) : Conformance.NestedCompanyResultTests(fixture), IClassFixture<SqlServerFixture>;
