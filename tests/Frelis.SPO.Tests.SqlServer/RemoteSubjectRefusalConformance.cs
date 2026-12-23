using Xunit;

namespace Frelis.SPO.Tests.SqlServer.Remote;

public sealed class RemoteSubjectRefusalTests(SqlServerRemoteFixture fixture) : global::Frelis.SPO.Tests.Remote.RemoteSubjectRefusalTests(fixture), IClassFixture<SqlServerRemoteFixture>;
