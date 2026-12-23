using Xunit;

namespace Frelis.SPO.Tests.SQLite.Remote;

public sealed class RemoteSubjectRefusalTests(SqliteRemoteFixture fixture) : global::Frelis.SPO.Tests.Remote.RemoteSubjectRefusalTests(fixture), IClassFixture<SqliteRemoteFixture>;
