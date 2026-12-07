using Xunit;

namespace Frelis.SPO.Tests.PostgreSQL;

// The tenant key providers, the key chain, its cache and invalidation on PostgreSQL (card P1.F16.3c).
public sealed class KeyProviderTests(PostgreSqlFixture fixture) : Conformance.KeyProviderTests(fixture), IClassFixture<PostgreSqlFixture>;
