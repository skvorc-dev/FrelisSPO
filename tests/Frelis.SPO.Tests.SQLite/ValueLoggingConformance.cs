using Xunit;

namespace Frelis.SPO.Tests.SQLite;

// Parameter values on request on SQLite (card P1.F23.4). The suite listens to spans, and while a layer that shows values lives every SQLite
// conversion of the process marks its value: not beside the allocation measurements.
[Collection(ProcessListenerCollection.Name)]
public sealed class ValueLoggingTests(SqliteFixture fixture) : Conformance.ValueLoggingTests(fixture), IClassFixture<SqliteFixture>;
