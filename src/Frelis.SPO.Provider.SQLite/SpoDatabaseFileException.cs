using Frelis.SPO.Provider.SQLite.Resources;

namespace Frelis.SPO.Provider.SQLite;

/// <summary>What is wrong with a database file the provider could not use.</summary>
/// <remarks>Experimental (D-64).</remarks>
public enum SpoDatabaseFileProblem
{
    /// <summary>The file is not a SQLite database (its header is not one).</summary>
    NotADatabase = 0,

    /// <summary>The file is a SQLite database, but its content is damaged.</summary>
    Corrupt = 1,
}

/// <summary>Thrown when a file given as the database is not a SQLite database or is damaged, so the provider cannot open it (SPO1194).</summary>
/// <remarks>
/// It is thrown while the connection is opened, before any FrankenSPO statement ran: the file is not changed. The message carries no
/// path and no SQL; the driver's exception, when there is one, is the <see cref="Exception.InnerException"/>. Restore the file from a backup.
/// Experimental (D-64).
/// </remarks>
public sealed class SpoDatabaseFileException : Exception
{
    /// <summary>The same code in every language.</summary>
    public const string ErrorCode = "SPO1194";

    internal SpoDatabaseFileException(SpoDatabaseFileProblem problem, Exception? inner)
        : base(problem == SpoDatabaseFileProblem.NotADatabase ? SqliteMessages.DatabaseFileNotADatabase : SqliteMessages.DatabaseFileCorrupt, inner)
        => Problem = problem;

    /// <summary>The stable error code, <see cref="ErrorCode"/>.</summary>
    public string Code => ErrorCode;

    /// <summary>What is wrong with the file.</summary>
    public SpoDatabaseFileProblem Problem { get; }
}
