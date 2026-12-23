using Xunit;

namespace Frelis.SPO.Tests.SqlServer;

// The security package where features meet (card DOCS.PROOF3).
[Collection(SchemaChangeCollection.Name)]
public sealed class SecurityMeetingPointTests(SqlServerFixture fixture) : global::Frelis.SPO.Tests.Security.SecurityMeetingPointTests(fixture), IClassFixture<SqlServerFixture>;
