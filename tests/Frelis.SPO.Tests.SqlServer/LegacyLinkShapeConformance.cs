using Xunit;

namespace Frelis.SPO.Tests.SqlServer;

public sealed class LegacyLinkShapeTests(SqlServerFixture fixture) : Conformance.LegacyLinkShapeTests(fixture), IClassFixture<SqlServerFixture>;
