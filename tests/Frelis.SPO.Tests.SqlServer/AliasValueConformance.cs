using Xunit;

namespace Frelis.SPO.Tests.SqlServer;

public sealed class AliasValueTests(SqlServerFixture fixture) : Conformance.AliasValueTests(fixture), IClassFixture<SqlServerFixture>;

public sealed class WiderScalarAliasTests(SqlServerFixture fixture) : Conformance.WiderScalarAliasTests(fixture), IClassFixture<SqlServerFixture>;

public sealed class ChildAliasTests(SqlServerFixture fixture) : Conformance.ChildAliasTests(fixture), IClassFixture<SqlServerFixture>;
