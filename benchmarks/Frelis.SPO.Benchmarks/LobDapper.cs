using Dapper;
using Microsoft.Data.Sqlite;

namespace Frelis.SPO.Benchmarks;

/// <summary>The Dapper side of the line-of-business scenarios on SQLite: parameterized SQL, a new connection per call (card P1.F6.1).</summary>
internal sealed class LobDapper(string connectionString, LobMode mode)
{
    private readonly LobSql sql = LobSql.For(mode);

    private SqliteConnection Open()
    {
        var connection = new SqliteConnection(connectionString);
        connection.Open();
        return connection;
    }

    public int GetByKey(Guid key)
    {
        using var connection = Open();
        var parameters = LobSql.Scope(mode);
        parameters.Add("id", key.ToString("D"));
        return connection.QuerySingleOrDefault<BenchmarkRow>($"SELECT {sql.ItemColumns} FROM {sql.Items} WHERE Id = @id{sql.ItemScope}", parameters)?.Value ?? -1;
    }

    public int List()
    {
        using var connection = Open();
        return connection.Query<BenchmarkRow>($"SELECT {sql.ItemColumns} FROM {sql.Items} WHERE Value >= 100 AND Value < 200{sql.ItemScope}", LobSql.Scope(mode)).AsList().Count;
    }

    public (int Count, int First) Page()
    {
        using var connection = Open();
        var rows = connection.Query<BenchmarkRow>(
            $"SELECT {sql.ItemColumns} FROM {sql.Items} WHERE Value >= {LobEnvironment.SecuredFloor}{sql.ItemScope} ORDER BY Value LIMIT {LobEnvironment.PageSize} OFFSET {LobEnvironment.PageSkip}",
            LobSql.Scope(mode)).AsList();
        return (rows.Count, rows.Count > 0 ? rows[0].Value : -1);
    }

    public (int Owners, int Children) Include()
    {
        using var connection = Open();
        var parameters = LobSql.Scope(mode);
        var owners = connection.Query<LobOwnerRow>($"SELECT {sql.OwnerColumns} FROM {sql.Owners} WHERE 1 = 1{sql.OwnerScope}", parameters).AsList();
        var children = connection.Query<LobChildRow>($"SELECT {sql.ChildColumns} FROM {sql.Children} WHERE 1 = 1{sql.ChildScope}", parameters).AsList();
        // The same grouping an ORM does: every child goes to its owner.
        var byOwner = children.ToLookup(c => c.Owner);
        var total = 0;
        foreach (var owner in owners)
            total += byOwner[owner.Id].Count();
        return (owners.Count, total);
    }

    public void CommitOne(Guid key, string description)
    {
        using var connection = Open();
        using var transaction = connection.BeginTransaction();
        var parameters = LobSql.Scope(mode);
        parameters.Add("id", key.ToString("D"));
        var row = connection.QuerySingleOrDefault<BenchmarkRow>($"SELECT {sql.ItemColumns} FROM {sql.Items} WHERE Id = @id{sql.ItemScope}", parameters, transaction)
            ?? throw new InvalidOperationException("The item to change was not found.");
        parameters.Add("d", description);
        parameters.Add("m", DateTime.UtcNow.Ticks);
        if (connection.Execute($"UPDATE {sql.Items} SET Description = @d, ModifiedAt = @m WHERE Id = @id{sql.ItemScope}", parameters, transaction) != 1)
            throw new InvalidOperationException($"The update of {row.Id} changed no row.");
        transaction.Commit();
    }

    public void CommitTen(int start)
    {
        using var connection = Open();
        using var transaction = connection.BeginTransaction();
        var now = DateTime.UtcNow.Ticks;
        var scope = mode == LobMode.Plain ? "" : (mode == LobMode.Company ? LobEnvironment.Companies[0] : LobEnvironment.Tenant).ToString("D");
        var rows = Enumerable.Range(start, 10).Select(i => new
        {
            Id = Guid.CreateVersion7().ToString("D"),
            CreatedAt = now,
            ModifiedAt = now,
            Name = $"Item {i:D4}",
            Description = $"Description for benchmark item {i:D4}",
            Value = i,
            s = scope,
        });
        connection.Execute(
            $"INSERT INTO {sql.Items} (Id, CreatedAt, ModifiedAt, Name, Description, Value{sql.ScopeColumn}) VALUES (@Id, @CreatedAt, @ModifiedAt, @Name, @Description, @Value{sql.ScopeParameter})",
            rows, transaction);
        transaction.Commit();
    }
}
