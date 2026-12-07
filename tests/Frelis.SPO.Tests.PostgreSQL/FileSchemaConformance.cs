using Xunit;

namespace Frelis.SPO.Tests.PostgreSQL;

public sealed class FileSchemaTests(PostgreSqlFixture fixture) : Conformance.FileSchemaTests(fixture), IClassFixture<PostgreSqlFixture>;
public sealed class FileMigrationTests(PostgreSqlFixture fixture) : Conformance.FileMigrationTests(fixture), IClassFixture<PostgreSqlFixture>;
public sealed class FileOwnershipTests(PostgreSqlFixture fixture) : Conformance.FileOwnershipTests(fixture), IClassFixture<PostgreSqlFixture>;
public sealed class FileContentTests(PostgreSqlFixture fixture) : Conformance.FileContentTests(fixture), IClassFixture<PostgreSqlFixture>;
public sealed class DatabaseFileStoreTests(PostgreSqlFixture fixture) : Conformance.DatabaseFileStoreTests(fixture), IClassFixture<PostgreSqlFixture>;
public sealed class FileSystemStoreTests(PostgreSqlFixture fixture) : Conformance.FileSystemStoreTests(fixture), IClassFixture<PostgreSqlFixture>;
public sealed class FileMaintenanceTests(PostgreSqlFixture fixture) : Conformance.FileMaintenanceTests(fixture), IClassFixture<PostgreSqlFixture>;
public sealed class FileScannerTests(PostgreSqlFixture fixture) : Conformance.FileScannerTests(fixture), IClassFixture<PostgreSqlFixture>;
public sealed class FileIsolationTests(PostgreSqlFixture fixture) : Conformance.FileIsolationTests(fixture), IClassFixture<PostgreSqlFixture>;

// Encrypted content of file properties (card P1.F5d.11).
public sealed class ProtectedFileTests(PostgreSqlFixture fixture) : Conformance.ProtectedFileTests(fixture), IClassFixture<PostgreSqlFixture>;
