using Xunit;

namespace Frelis.SPO.Tests.SQLite;

public sealed class FileSchemaTests(SqliteFixture fixture) : Conformance.FileSchemaTests(fixture), IClassFixture<SqliteFixture>;
public sealed class FileMigrationTests(SqliteFixture fixture) : Conformance.FileMigrationTests(fixture), IClassFixture<SqliteFixture>;
public sealed class FileOwnershipTests(SqliteFixture fixture) : Conformance.FileOwnershipTests(fixture), IClassFixture<SqliteFixture>;
public sealed class FileContentTests(SqliteFixture fixture) : Conformance.FileContentTests(fixture), IClassFixture<SqliteFixture>;
public sealed class DatabaseFileStoreTests(SqliteFixture fixture) : Conformance.DatabaseFileStoreTests(fixture), IClassFixture<SqliteFixture>;
public sealed class FileSystemStoreTests(SqliteFixture fixture) : Conformance.FileSystemStoreTests(fixture), IClassFixture<SqliteFixture>;
public sealed class FileMaintenanceTests(SqliteFixture fixture) : Conformance.FileMaintenanceTests(fixture), IClassFixture<SqliteFixture>;
public sealed class FileScannerTests(SqliteFixture fixture) : Conformance.FileScannerTests(fixture), IClassFixture<SqliteFixture>;
public sealed class FileIsolationTests(SqliteFixture fixture) : Conformance.FileIsolationTests(fixture), IClassFixture<SqliteFixture>;

// Encrypted content of file properties (card P1.F5d.11).
public sealed class ProtectedFileTests(SqliteFixture fixture) : Conformance.ProtectedFileTests(fixture), IClassFixture<SqliteFixture>;
