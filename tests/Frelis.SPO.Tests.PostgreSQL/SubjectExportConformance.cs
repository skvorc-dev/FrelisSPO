using Xunit;

namespace Frelis.SPO.Tests.PostgreSQL;

public sealed class SubjectExportTests(PostgreSqlFixture fixture) : Conformance.SubjectExportTests(fixture), IClassFixture<PostgreSqlFixture>;
