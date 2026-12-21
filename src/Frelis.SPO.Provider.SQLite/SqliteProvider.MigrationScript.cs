using Frelis.SPO.Abstractions.Providers;
using Frelis.SPO.Core.Migrations;
using Frelis.SPO.Provider.SQLite.Data;
using Microsoft.Data.Sqlite;

namespace Frelis.SPO.Provider.SQLite;

public sealed partial class SqliteProvider : IMigrationScriptConnectionSource
{
    ISpoConnection IMigrationScriptConnectionSource.OpenForMigrationScript(string? connectionString) => OpenForMigrationScript(connectionString);

    ValueTask<ISpoConnection> IMigrationScriptConnectionSource.OpenForMigrationScriptAsync(string? connectionString, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        // Microsoft.Data.Sqlite opens synchronously for both entry points.
        return ValueTask.FromResult(OpenForMigrationScript(connectionString));
    }

    private ISpoConnection OpenForMigrationScript(string? connectionString)
    {
        ArgumentNullException.ThrowIfNull(connectionString);
        var settings = new SqliteConnectionStringBuilder(connectionString) { Pooling = false };
        var empty = false;
        if (IsFileDatabase(settings))
        {
            // The empty state of a missing file can be read from a private in-memory database without creating the target file.
            if (IsMissingOrdinaryFile(settings.DataSource) && settings.Mode == SqliteOpenMode.ReadWriteCreate)
            {
                settings.DataSource = ":memory:";
                settings.Mode = SqliteOpenMode.Memory;
                settings.Cache = SqliteCacheMode.Private;
                empty = true;
            }
            else
                settings.Mode = SqliteOpenMode.ReadOnly;
        }

        var connection = new SqliteConnection(settings.ToString());
        try
        {
            connection.Open();
            Text.SqliteText.Register(connection, collations.Values);
            // The application's registrations (functions a mapped view uses) are needed to read an existing catalog; the stand-in for a
            // missing file has none to read and stays free of application code. The target stays read-only.
            if (!empty)
                RunConnectionHook(connection);
            Execute(connection, "PRAGMA query_only = ON");
            return new SqliteSpoConnection(connection);
        }
        catch
        {
            connection.Dispose();
            throw;
        }
    }

    private static bool IsMissingOrdinaryFile(string path)
    {
        if (path.StartsWith("file:", StringComparison.OrdinalIgnoreCase))
            return false;
        try
        {
            _ = File.GetAttributes(path);
            return false;
        }
        catch (IOException exception) when (exception is FileNotFoundException or DirectoryNotFoundException)
        {
            return true;
        }
    }
}
