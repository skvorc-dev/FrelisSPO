using System.Text.Json;
using Frelis.SPO.Abstractions.Audit;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Audit;
using Frelis.SPO.Core.Sql;
using Frelis.SPO.Provider.SqlServer.Sql;
using Xunit;

namespace Frelis.SPO.Tests.Golden;

/// <summary>Renders the audit page and count against the real SQL Server parameter budget without opening a connection.</summary>
public sealed class SqlServerAuditVisibilityTests
{
    private static readonly SqlServerDialect Dialect = new("dbo");
    private static readonly SqlRenderer Renderer = new(Dialect, (_, value, _) => value ?? DBNull.Value);

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    [InlineData(false, true)]
    public void TheFullDeniedEndpointAndTableListsFitAnAuditStatement(bool paging, bool companyMode)
    {
        var numbers = Enumerable.Range(1, Dialect.MaxParameters + 7);
        var names = numbers.Select(number => FormattableString.Invariant($"restricted_table_{number}")).ToArray();
        var ids = numbers.Select(number => (IReadOnlyList<object>)[new Guid(number, 0, 0, new byte[8])]).ToArray();
        var table = AuditTables.AuditTable(null, new SpoStorageFormats(), Dialect.MaxIdentifierLength, tenantMode: false, companyMode: companyMode);
        var visibleEntity = new SpoOrPredicate(
            new SpoNullCheckPredicate(AuditTables.EntityId, true),
            new SpoNotPredicate(new SpoKeyInPredicate([AuditTables.EntityId], ids)));
        var deniedWrite = new SpoAndPredicate(
            new SpoComparisonPredicate(AuditTables.Kind, SpoComparisonOperator.Equal, (int)SpoAuditKind.RawWrite),
            new SpoListHeaderPredicate(AuditTables.Reason, AuditEntryBuilder.RawWriteTablesPrefix, AuditEntryBuilder.RawWriteTablesEnd, names));
        var deniedLink = new SpoAndPredicate(
            new SpoOrPredicate(
                new SpoComparisonPredicate(AuditTables.Kind, SpoComparisonOperator.Equal, (int)SpoAuditKind.LinkAdded),
                new SpoComparisonPredicate(AuditTables.Kind, SpoComparisonOperator.Equal, (int)SpoAuditKind.LinkRemoved)),
            new SpoOrPredicate(
                new SpoKeyInPredicate([AuditTables.EntityId], ids),
                new SpoKeyInPredicate([AuditTables.RelatedEntityId], ids)));
        var since = new SpoComparisonPredicate(AuditTables.OccurredAt, SpoComparisonOperator.GreaterThanOrEqual,
            new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        SpoPredicate where = new SpoAndPredicate(since, new SpoAndPredicate(visibleEntity, new SpoNotPredicate(deniedWrite)));
        if (companyMode)
        {
            var sharedEntity = new SpoOrPredicate(new SpoNullCheckPredicate(AuditTables.EntityKey, true), visibleEntity);
            var shared = new SpoAndPredicate(new SpoNullCheckPredicate(AuditTables.CompanyId, true), sharedEntity);
            var activeCompany = new SpoComparisonPredicate(AuditTables.CompanyId, SpoComparisonOperator.Equal, new Guid("0195f3a0-0000-7000-8000-000000000bee"));
            where = new SpoAndPredicate(new SpoOrPredicate(shared, activeCompany), where);
        }
        where = new SpoAndPredicate(where, new SpoNotPredicate(deniedLink));
        var query = new SpoQuery(table, where, [], null, null);

        var statement = paging
            ? Renderer.Select(query with { OrderBy = [new SpoOrdering(AuditTables.OccurredAt, true)], Skip = 1, Take = 2 })
            : Renderer.Count(query);

        Assert.True(statement.Parameters.Count <= Dialect.MaxParameters);
        Assert.Contains(AuditTables.RelatedEntityId, statement.Text, StringComparison.Ordinal);
        var deniedNames = Assert.Single(statement.Parameters.OfType<string>(), value => value.Contains(names[0], StringComparison.Ordinal));
        Assert.Equal(names, JsonSerializer.Deserialize<string[]>(deniedNames));
        Assert.DoesNotContain(names[0], statement.Text, StringComparison.Ordinal);
    }
}
