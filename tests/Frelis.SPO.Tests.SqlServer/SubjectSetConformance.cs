using Xunit;

namespace Frelis.SPO.Tests.SqlServer;

public sealed class SubjectSetTests(SqlServerFixture fixture) : Conformance.SubjectSetTests(fixture), IClassFixture<SqlServerFixture>;
