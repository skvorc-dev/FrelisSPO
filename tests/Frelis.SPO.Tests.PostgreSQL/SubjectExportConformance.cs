using Xunit;

namespace Frelis.SPO.Tests.PostgreSQL;

public sealed class SubjectExportTests(PostgreSqlFixture fixture) : Conformance.SubjectExportTests(fixture), IClassFixture<PostgreSqlFixture>;

public sealed class SubjectExportExtensionTests(PostgreSqlFixture fixture) : Conformance.SubjectExportExtensionTests(fixture), IClassFixture<PostgreSqlFixture>;
