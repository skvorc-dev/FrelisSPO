using Xunit;

namespace Frelis.SPO.Tests.SqlServer;

// The key table spo_keys and its store on SqlServer (card P1.F16.3a): created, checked, written, raced and destroyed.
public sealed class KeyStoreTests(SqlServerFixture fixture) : Conformance.KeyStoreTests(fixture), IClassFixture<SqlServerFixture>;
