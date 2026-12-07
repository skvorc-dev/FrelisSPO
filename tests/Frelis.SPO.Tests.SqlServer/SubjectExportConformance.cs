using Xunit;

namespace Frelis.SPO.Tests.SqlServer;

public sealed class SubjectExportTests(SqlServerFixture fixture) : Conformance.SubjectExportTests(fixture), IClassFixture<SqlServerFixture>;

public sealed class SubjectExportExtensionTests(SqlServerFixture fixture) : Conformance.SubjectExportExtensionTests(fixture), IClassFixture<SqlServerFixture>;
