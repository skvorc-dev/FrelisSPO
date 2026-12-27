using System.Globalization;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Provider.SqlServer.Data;
using Xunit;

namespace Frelis.SPO.Tests.SqlServer;

// The security re-check inside the commit on SqlServer (card P1.F14.5).
[Collection(SchemaChangeCollection.Name)]
public sealed class CommitRecheckTests(SqlServerFixture fixture) : global::Frelis.SPO.Tests.Security.CommitRecheckTests(fixture), IClassFixture<SqlServerFixture>
{
    protected override bool? HasWaitingCommit(ISpoObjectSpace lockHolder)
    {
        var connection = (SqlServerSpoConnection)((SpoObjectSpace)lockHolder).RowConnection!;
        var holder = connection.Connection.ServerProcessId;
        var sql = FormattableString.Invariant($"SELECT count(*) FROM sys.dm_exec_requests WHERE database_id=DB_ID() AND blocking_session_id={holder} AND wait_type LIKE N'LCK[_]M[_]%'");
        return Convert.ToInt64(Db.Scalar(sql), CultureInfo.InvariantCulture) > 0;
    }
}
