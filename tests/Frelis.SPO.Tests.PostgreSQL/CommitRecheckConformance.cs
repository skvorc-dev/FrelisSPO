using System.Globalization;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Provider.PostgreSQL.Data;
using Xunit;

namespace Frelis.SPO.Tests.PostgreSQL;

// The security re-check inside the commit on PostgreSQL (card P1.F14.5).
public sealed class CommitRecheckTests(PostgreSqlFixture fixture) : global::Frelis.SPO.Tests.Security.CommitRecheckTests(fixture), IClassFixture<PostgreSqlFixture>
{
    protected override bool? HasWaitingCommit(ISpoObjectSpace lockHolder)
    {
        var connection = (PostgreSqlSpoConnection)((SpoObjectSpace)lockHolder).RowConnection!;
        var holder = connection.Raw.ProcessID;
        var sql = FormattableString.Invariant($"SELECT count(*) FROM pg_stat_activity WHERE datname=current_database() AND wait_event_type='Lock' AND {holder} = ANY(pg_blocking_pids(pid))");
        return Convert.ToInt64(Db.Scalar(sql), CultureInfo.InvariantCulture) > 0;
    }
}
