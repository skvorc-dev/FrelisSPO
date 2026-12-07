using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Query;

namespace Frelis.SPO.Tests.Conformance;

/// <summary>
/// Raw reads of the tests that are not about the read-only rule: they accept a provider that cannot enforce read-only in the database
/// (SQL Server), as the card P1.F21.3a requires of the call. The read-only suite (<see cref="RawSqlGuardTests"/>) uses the plain overloads.
/// </summary>
internal static class RawSqlTestExtensions
{
    private static readonly SpoSqlOptions Accept = new() { AcceptNotEnforcedReadOnly = true };

    public static ISpoSqlQuery<T> Raw<T>(this ISpoObjectSpace space, ref SpoSqlInterpolatedStringHandler sql) => space.SqlQuery<T>(ref sql, Accept);

    public static ISpoSqlQuery<T> Raw<T>(this ISpoObjectSpace space, string sql, SpoSqlParameters parameters) => space.SqlQuery<T>(sql, parameters, Accept);
}
