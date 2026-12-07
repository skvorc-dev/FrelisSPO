using System.Diagnostics;
using Npgsql;
using Frelis.SPO.Tests.Conformance;

namespace Frelis.SPO.Tests.PostgreSQL;

/// <summary>
/// Finds the PostgreSQL server the tests run against: the <c>FRANKENSPO_PG</c> connection string, else a throwaway Docker container.
/// </summary>
/// <remarks>
/// CI sets <c>FRANKENSPO_PG</c> (a service container with a throwaway password) and <c>FRANKENSPO_PG_REQUIRED</c>, so a missing server
/// fails the run there instead of skipping it. Elsewhere, with neither a connection string nor Docker, the tests skip with a message.
/// </remarks>
public static class PostgreSqlServer
{
    private const string Image = "postgres:17-alpine";
    private const string ThrowawayPassword = "postgres";

    private static readonly Lazy<(string? ConnectionString, string? Problem)> Server = new(Start);
    private static readonly Lazy<string?> RunDatabase = new(CreateRunDatabase);

    /// <summary>The admin connection string of the server, or <c>null</c> if there is none.</summary>
    public static string? ConnectionString => Server.Value.ConnectionString;

    /// <summary>
    /// The connection string of the one database this test process works in (every test makes its own schema there), or the admin
    /// connection string when that database cannot be created, or <c>null</c> if there is no server.
    /// </summary>
    /// <remarks>
    /// Schemas used to be made in the maintenance database. Thousands of CREATE SCHEMA / DROP SCHEMA CASCADE there left the system
    /// catalogs of that database gigabytes in size, full of dead rows that autovacuum could not keep up with. Every new Npgsql data source
    /// reads those catalogs to load types, so on a busy machine opens and catalog queries sometimes ran past the 15 s connection timeout
    /// (Npgsql "Timeout during reading attempt"). A database of its own per run starts with small catalogs and is dropped when the
    /// process ends, so nothing piles up between runs.
    /// </remarks>
    public static string? RunConnectionString
    {
        get
        {
            var admin = ConnectionString;
            return admin is null ? null : RunDatabase.Value ?? admin;
        }
    }

    /// <summary>True when a missing server must fail the run (CI).</summary>
    public static bool Required => Environment.GetEnvironmentVariable("FRANKENSPO_PG_REQUIRED") is { Length: > 0 };

    /// <summary>Why the server is unavailable, or <c>null</c> when it is there. Always <c>null</c> when <see cref="Required"/>: the fixture then fails with the cause.</summary>
    public static string? Unavailable => Server.Value.ConnectionString is null && !Required ? Server.Value.Problem : null;

    /// <summary>The cause of the failure when the server is required and missing.</summary>
    public static string? Problem => Server.Value.Problem;

    private static (string?, string?) Start()
    {
        var configured = Environment.GetEnvironmentVariable("FRANKENSPO_PG");
        if (!string.IsNullOrWhiteSpace(configured))
            return (configured, null);

        const string none = "No PostgreSQL server: set FRANKENSPO_PG to a connection string, or start Docker so the tests can run a throwaway "
            + Image + " container. These tests skip here and always run in CI.";
        if (Environment.GetEnvironmentVariable("CI") is { Length: > 0 })
            return (null, none);
        try
        {
            var id = Docker("run", "-d", "--rm", "-p", "127.0.0.1::5432", "-e", "POSTGRES_PASSWORD=" + ThrowawayPassword, Image);
            AppDomain.CurrentDomain.ProcessExit += (_, _) => TryDocker("stop", "-t", "1", id);
            var port = Docker("port", id, "5432/tcp").Split('\n')[0].Split(':')[^1].Trim();
            var connectionString = $"Host=127.0.0.1;Port={port};Username=postgres;Password={ThrowawayPassword};Database=postgres;Pooling=false";
            for (var attempt = 0; attempt < 60; attempt++)
            {
                try
                {
                    using var probe = new NpgsqlConnection(connectionString);
                    probe.Open();
                    // The image restarts once after initialisation; wait until it stays up.
                    Thread.Sleep(1500);
                    using var again = new NpgsqlConnection(connectionString);
                    again.Open();
                    return (connectionString, null);
                }
                catch (Exception)
                {
                    Thread.Sleep(500);
                }
            }

            return (null, "The throwaway " + Image + " container did not accept connections in time.");
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            return (null, none);
        }
    }

    private static string? CreateRunDatabase()
    {
        var admin = ConnectionString;
        if (admin is null)
            return null;
        var name = PostgreSqlDatabase.NewDatabaseName("run");
        try
        {
            using (var connection = new NpgsqlConnection(admin))
            {
                connection.Open();
                using var create = connection.CreateCommand();
                create.CommandText = $"CREATE DATABASE \"{name}\"";
                create.ExecuteNonQuery();
            }
        }
        catch (Exception ex) when (ex is NpgsqlException or InvalidOperationException)
        {
            return null; // no right to create databases: work in the database of the admin connection, as before
        }

        // FORCE only ever ends this process's own sessions: the name is unique to this run. A killed run leaves the database
        // to the leftover cleanup (older than six hours).
        AppDomain.CurrentDomain.ProcessExit += (_, _) =>
        {
            try
            {
                using var connection = new NpgsqlConnection(admin);
                connection.Open();
                using var drop = connection.CreateCommand();
                drop.CommandText = $"DROP DATABASE IF EXISTS \"{name}\" WITH (FORCE)";
                drop.ExecuteNonQuery();
            }
            catch (Exception ex) when (ex is NpgsqlException or InvalidOperationException)
            {
                // Best effort: a leftover is dropped by a later run.
            }
        };
        return new NpgsqlConnectionStringBuilder(admin) { Database = name }.ConnectionString;
    }

    private static string Docker(params string[] arguments)
    {
        var info = new ProcessStartInfo("docker") { RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var argument in arguments)
            info.ArgumentList.Add(argument);
        using var process = Process.Start(info) ?? throw new InvalidOperationException("docker did not start");
        var output = process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        return process.ExitCode == 0 ? output.Trim() : throw new InvalidOperationException("docker " + arguments[0] + " failed");
    }

    private static void TryDocker(params string[] arguments)
    {
        try
        {
            Docker(arguments);
        }
        catch (Exception)
        {
            // Best effort: the container was started with --rm and is only a test database.
        }
    }
}

/// <summary>Tells the conformance suite why it cannot run here, and lists the tests that are known to fail on PostgreSQL.</summary>
public static class PostgreSqlEnvironment
{
    public static string? SkipReason => PostgreSqlServer.Unavailable;

    /// <summary>The one list of known failures (PG-01): each entry names the card that makes the test pass. Delete entries as they do.</summary>
    public static IReadOnlyDictionary<string, string> KnownFailures { get; } = new Dictionary<string, string>();
}
