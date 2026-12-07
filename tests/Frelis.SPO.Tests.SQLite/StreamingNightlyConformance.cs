using Xunit;

namespace Frelis.SPO.Tests.SQLite;

// The 200 000-row streaming memory test on SQLite, nightly only (card P1.F18.6c): set FRANKENSPO_NIGHTLY=1 to run it.
public sealed class StreamingNightlyTests(SqliteFixture fixture) : Conformance.StreamingNightlyTests(fixture), IClassFixture<SqliteFixture>;
