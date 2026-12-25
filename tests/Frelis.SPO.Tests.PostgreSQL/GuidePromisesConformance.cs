using Xunit;

namespace Frelis.SPO.Tests.PostgreSQL;

// Guide promises about bulk deletes, file content in blocks, soft-deleted targets and company choices (#557).
public sealed class HierarchyOwnedBulkTests(PostgreSqlFixture fixture) : Conformance.HierarchyOwnedBulkTests(fixture), IClassFixture<PostgreSqlFixture>;
public sealed class DatabaseFileBlockTests(PostgreSqlFixture fixture) : Conformance.DatabaseFileBlockTests(fixture), IClassFixture<PostgreSqlFixture>;
public sealed class SoftDeletedTargetTests(PostgreSqlFixture fixture) : Conformance.SoftDeletedTargetTests(fixture), IClassFixture<PostgreSqlFixture>;
public sealed class NestedCompanyResultTests(PostgreSqlFixture fixture) : Conformance.NestedCompanyResultTests(fixture), IClassFixture<PostgreSqlFixture>;
