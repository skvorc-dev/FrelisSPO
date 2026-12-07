using Xunit;

namespace Frelis.SPO.Tests.SqlServer;

public sealed class SubjectExportTests(SqlServerFixture fixture) : Conformance.SubjectExportTests(fixture), IClassFixture<SqlServerFixture>;
