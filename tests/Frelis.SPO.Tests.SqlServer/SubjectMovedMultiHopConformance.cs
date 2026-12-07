using Xunit;

namespace Frelis.SPO.Tests.SqlServer;

public sealed class SubjectMovedMultiHopTests(SqlServerFixture fixture) : Conformance.SubjectMovedMultiHopTests(fixture), IClassFixture<SqlServerFixture>;
