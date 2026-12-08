using Xunit;

namespace Frelis.SPO.Tests.PostgreSQL;

public sealed class AliasValueTests(PostgreSqlFixture fixture) : Conformance.AliasValueTests(fixture), IClassFixture<PostgreSqlFixture>;

public sealed class WiderScalarAliasTests(PostgreSqlFixture fixture) : Conformance.WiderScalarAliasTests(fixture), IClassFixture<PostgreSqlFixture>;

public sealed class ChildAliasTests(PostgreSqlFixture fixture) : Conformance.ChildAliasTests(fixture), IClassFixture<PostgreSqlFixture>;
