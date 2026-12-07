using Xunit;

namespace Frelis.SPO.Tests.SqlServer;

// The tenant key providers, the key chain, its cache and invalidation on SqlServer (card P1.F16.3c).
public sealed class KeyProviderTests(SqlServerFixture fixture) : Conformance.KeyProviderTests(fixture), IClassFixture<SqlServerFixture>;
