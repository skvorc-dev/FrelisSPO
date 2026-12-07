using Microsoft.Data.SqlClient;
using Frelis.SPO.Provider.SqlServer.Resources;

namespace Frelis.SPO.Provider.SqlServer;

/// <summary>
/// Creates a missing database the way FrankenSPO needs it: the binary collation, <c>READ_COMMITTED_SNAPSHOT</c> and snapshot isolation
/// on, before first use (card P1.F12.1). An existing database is never altered.
/// </summary>
/// <remarks>
/// It connects to <c>master</c> on the same server with the application's own connection string, so the login needs the right to
/// create a database. The database name comes from that connection string and is quoted as an identifier.
/// </remarks>
internal static class SqlServerDatabaseCreator
{
    // "Cannot open database requested by the login": the database is not there (or this login may not see it).
    private const int CannotOpenDatabase = 4060;
    private const int DatabaseAlreadyExists = 1801;
    private const int MaximumNameLength = 128;

    public static bool IsDatabaseMissing(SqlException exception)
    {
        ArgumentNullException.ThrowIfNull(exception);
        foreach (SqlError error in exception.Errors)
        {
            if (error.Number == CannotOpenDatabase)
                return true;
        }
        return false;
    }

    /// <summary>Creates the database the connection string names, if it is not there. True when this call created it.</summary>
    public static bool CreateIfMissing(string connectionString)
    {
        var target = new SqlConnectionStringBuilder(connectionString);
        var name = target.InitialCatalog;
        if (string.IsNullOrWhiteSpace(name) || name.Length > MaximumNameLength)
            throw new SpoSqlServerActivationException(SpoSqlServerActivationKind.DatabaseMissing, SqlServerMessages.DatabaseNameMissing);

        // Pooling off: this connection is used once, and a pooled one would keep a session open on the server's master database.
        var master = new SqlConnectionStringBuilder(connectionString) { InitialCatalog = "master", Pooling = false };
        using var connection = new SqlConnection(master.ConnectionString);
        connection.Open();
        if (Exists(connection, name))
            return false;

        var quoted = Quote(name);
        try
        {
            Execute(connection, "CREATE DATABASE " + quoted + " COLLATE " + SqlServerActivationChecks.RequiredCollation);
        }
        catch (SqlException ex) when (HasNumber(ex, DatabaseAlreadyExists))
        {
            // Another process created it between the check and the statement: it is theirs, and it is checked like any existing one.
            return false;
        }
        Execute(connection, "ALTER DATABASE " + quoted + " SET ALLOW_SNAPSHOT_ISOLATION ON");
        Execute(connection, "ALTER DATABASE " + quoted + " SET READ_COMMITTED_SNAPSHOT ON");
        return true;
    }

    private static bool Exists(SqlConnection connection, string name)
    {
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT DB_ID(@name)";
        command.Parameters.Add(new SqlParameter("@name", System.Data.SqlDbType.NVarChar, MaximumNameLength) { Value = name });
        return command.ExecuteScalar() is not (null or DBNull);
    }

    private static void Execute(SqlConnection connection, string sql)
    {
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }

    private static bool HasNumber(SqlException exception, int number)
    {
        foreach (SqlError error in exception.Errors)
        {
            if (error.Number == number)
                return true;
        }
        return false;
    }

    // A database name cannot be a parameter of CREATE DATABASE; brackets with ] doubled make any name one identifier.
    internal static string Quote(string name) => "[" + name.Replace("]", "]]", StringComparison.Ordinal) + "]";
}
