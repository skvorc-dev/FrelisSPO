using Xunit;

namespace Frelis.SPO.Tests.SqlServer;

public sealed class FileSchemaTests(SqlServerFixture fixture) : Conformance.FileSchemaTests(fixture), IClassFixture<SqlServerFixture>;
public sealed class FileMigrationTests(SqlServerFixture fixture) : Conformance.FileMigrationTests(fixture), IClassFixture<SqlServerFixture>;
public sealed class FileOwnershipTests(SqlServerFixture fixture) : Conformance.FileOwnershipTests(fixture), IClassFixture<SqlServerFixture>;
public sealed class FileContentTests(SqlServerFixture fixture) : Conformance.FileContentTests(fixture), IClassFixture<SqlServerFixture>;
public sealed class DatabaseFileStoreTests(SqlServerFixture fixture) : Conformance.DatabaseFileStoreTests(fixture), IClassFixture<SqlServerFixture>;
public sealed class FileSystemStoreTests(SqlServerFixture fixture) : Conformance.FileSystemStoreTests(fixture), IClassFixture<SqlServerFixture>;
public sealed class FileMaintenanceTests(SqlServerFixture fixture) : Conformance.FileMaintenanceTests(fixture), IClassFixture<SqlServerFixture>;
public sealed class FileScannerTests(SqlServerFixture fixture) : Conformance.FileScannerTests(fixture), IClassFixture<SqlServerFixture>;
public sealed class FileIsolationTests(SqlServerFixture fixture) : Conformance.FileIsolationTests(fixture), IClassFixture<SqlServerFixture>;

// Encrypted content of file properties (card P1.F5d.11).
public sealed class ProtectedFileTests(SqlServerFixture fixture) : Conformance.ProtectedFileTests(fixture), IClassFixture<SqlServerFixture>;
