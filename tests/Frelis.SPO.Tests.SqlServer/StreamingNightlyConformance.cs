using Xunit;

namespace Frelis.SPO.Tests.SqlServer;

// The 200 000-row streaming memory test on SqlServer, nightly only (card P1.F18.6c): set FRANKENSPO_NIGHTLY=1 to run it.
public sealed class StreamingNightlyTests(SqlServerFixture fixture) : Conformance.StreamingNightlyTests(fixture), IClassFixture<SqlServerFixture>;
