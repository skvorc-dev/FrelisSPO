using Xunit;

namespace Frelis.SPO.Tests.SQLite;

// Guide promises about bulk deletes, file content in blocks, soft-deleted targets and company choices (#557).
public sealed class HierarchyOwnedBulkTests(SqliteFixture fixture) : Conformance.HierarchyOwnedBulkTests(fixture), IClassFixture<SqliteFixture>;
public sealed class DatabaseFileBlockTests(SqliteFixture fixture) : Conformance.DatabaseFileBlockTests(fixture), IClassFixture<SqliteFixture>;
public sealed class SoftDeletedTargetTests(SqliteFixture fixture) : Conformance.SoftDeletedTargetTests(fixture), IClassFixture<SqliteFixture>;
public sealed class NestedCompanyResultTests(SqliteFixture fixture) : Conformance.NestedCompanyResultTests(fixture), IClassFixture<SqliteFixture>;
