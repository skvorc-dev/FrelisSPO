using Xunit;

namespace Frelis.SPO.Tests.SqlServer;

public sealed class AliasValueTests(SqlServerFixture fixture) : Conformance.AliasValueTests(fixture), IClassFixture<SqlServerFixture>;
