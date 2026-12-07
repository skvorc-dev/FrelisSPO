using Xunit;

namespace Frelis.SPO.Tests.PostgreSQL;

// The 200 000-row streaming memory test on PostgreSQL, nightly only (card P1.F18.6c): set FRANKENSPO_NIGHTLY=1 to run it.
public sealed class StreamingNightlyTests(PostgreSqlFixture fixture) : Conformance.StreamingNightlyTests(fixture), IClassFixture<PostgreSqlFixture>;
