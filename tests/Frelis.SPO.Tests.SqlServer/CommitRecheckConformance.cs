using Xunit;

namespace Frelis.SPO.Tests.SqlServer;

// The security re-check inside the commit on SqlServer (card P1.F14.5).
[Collection(SchemaChangeCollection.Name)]
public sealed class CommitRecheckTests(SqlServerFixture fixture) : global::Frelis.SPO.Tests.Security.CommitRecheckTests(fixture), IClassFixture<SqlServerFixture>;
