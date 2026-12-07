using Xunit;

namespace Frelis.SPO.Tests.PostgreSQL;

// The key table spo_keys and its store on PostgreSQL (card P1.F16.3a): created, checked, written, raced and destroyed.
public sealed class KeyStoreTests(PostgreSqlFixture fixture) : Conformance.KeyStoreTests(fixture), IClassFixture<PostgreSqlFixture>;
