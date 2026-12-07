using Frelis.SPO.Tests.Conformance;

namespace Frelis.SPO.Tests.SqlServer;

/// <summary>Finds the SQL Server the tests run against: the <c>FRANKENSPO_MSSQL</c> connection string, and nothing else.</summary>
/// <remarks>
/// The tests never start a server themselves. Without the variable they skip with a clear message. The gate sets
/// <c>FRANKENSPO_MSSQL</c> and <c>FRANKENSPO_MSSQL_REQUIRED</c>, so a missing server fails there instead of skipping. The connection
/// string names a login that may create databases; no password or connection string is in the repository.
/// </remarks>
public static class SqlServerServer
{
    private const string None =
        "No SQL Server: set FRANKENSPO_MSSQL to the connection string of a SQL Server 2022 (or newer) whose login may create databases. " +
        "These tests skip here and run in the gate.";

    /// <summary>The server's connection string, or null when there is none.</summary>
    public static string? ConnectionString { get; } =
        Environment.GetEnvironmentVariable("FRANKENSPO_MSSQL") is { } configured && !string.IsNullOrWhiteSpace(configured) ? configured : null;

    /// <summary>True when the run must not skip: a missing server then fails the tests.</summary>
    public static bool Required => Environment.GetEnvironmentVariable("FRANKENSPO_MSSQL_REQUIRED") is { Length: > 0 };

    /// <summary>Why the tests skip, or null when they run (a server is there, or it is required and its absence must fail).</summary>
    public static string? Unavailable => ConnectionString is null && !Required ? None : null;

    /// <summary>The connection string, or the failure of a required server that is not there.</summary>
    public static string RequireConnectionString() =>
        ConnectionString ?? throw new InvalidOperationException(
            Required ? "FRANKENSPO_MSSQL_REQUIRED is set but FRANKENSPO_MSSQL is not: there is no SQL Server to test against." : None);
}

/// <summary>What the conformance attributes read for this test assembly.</summary>
public static class SqlServerEnvironment
{
    public static string? SkipReason => SqlServerServer.Unavailable;

    public static IReadOnlyDictionary<string, string> KnownFailures { get; } = new Dictionary<string, string>();
}
