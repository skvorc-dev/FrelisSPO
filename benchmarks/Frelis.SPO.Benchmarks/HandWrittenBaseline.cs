using Microsoft.Data.Sqlite;

namespace Frelis.SPO.Benchmarks;

/// <summary>
/// The hand-written data access of the get-by-key ratio (D-105 (7), card P1.F6.1): plain ADO.NET on SQLite, a new connection and command per
/// call, parameters, ordinal reads, the same SQL shape as FrankenSPO's statement (the key and the mode's restriction in the WHERE clause).
/// It is the floor a library is measured against, not a competitor: it maps nothing and tracks nothing.
/// </summary>
internal sealed class HandWrittenBaseline
{
    private readonly string connectionString;
    private readonly LobMode mode;
    private readonly string sql;

    public HandWrittenBaseline(string connectionString, LobMode mode)
    {
        this.connectionString = connectionString;
        this.mode = mode;
        var layout = LobSql.For(mode);
        sql = $"SELECT {layout.ItemColumns} FROM {layout.Items} WHERE Id = @id{layout.ItemScope}";
    }

    /// <summary>Reads the item with <paramref name="key"/>; null when there is no such row (or the mode's restriction hides it).</summary>
    public BenchmarkRow? GetByKey(Guid key)
    {
        using var connection = new SqliteConnection(connectionString);
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.Parameters.AddWithValue("@id", key.ToString("D"));
        switch (mode)
        {
            case LobMode.Company:
                command.Parameters.AddWithValue("@c0", LobEnvironment.Companies[0].ToString("D"));
                command.Parameters.AddWithValue("@c1", LobEnvironment.Companies[1].ToString("D"));
                command.Parameters.AddWithValue("@c2", LobEnvironment.Companies[2].ToString("D"));
                break;
            case LobMode.Secured:
                command.Parameters.AddWithValue("@t", LobEnvironment.Tenant.ToString("D"));
                break;
        }

        using var reader = command.ExecuteReader();
        if (!reader.Read())
            return null;
        return new BenchmarkRow
        {
            Id = Guid.Parse(reader.GetString(0)),
            CreatedAt = new DateTime(reader.GetInt64(1), DateTimeKind.Utc),
            ModifiedAt = new DateTime(reader.GetInt64(2), DateTimeKind.Utc),
            CreatedBy = reader.IsDBNull(3) ? null : reader.GetString(3),
            ModifiedBy = reader.IsDBNull(4) ? null : reader.GetString(4),
            Name = reader.GetString(5),
            Description = reader.GetString(6),
            Value = reader.GetInt32(7),
            CompanyId = mode == LobMode.Company ? reader.GetString(8) : null,
            TenantId = mode == LobMode.Secured ? reader.GetString(8) : null,
        };
    }
}
