using Frelis.SPO.Abstractions.Resources;
using Frelis.SPO.Abstractions.Schema;

namespace Frelis.SPO.Abstractions.Migrations;

/// <summary>Thrown when an existing database cannot be adopted at a baseline; nothing was written (D-68, MG-12).</summary>
/// <remarks>The message names streams, tables, columns and the foreign version, never SQL text or row values. Experimental (D-64).</remarks>
public sealed class SpoMigrationAdoptionException : Exception
{
    /// <summary>The database does not match the baseline snapshot.</summary>
    public const string MismatchCode = "SPO1059";

    /// <summary>The foreign version is missing, unreadable or unknown.</summary>
    public const string UnknownForeignVersionCode = "SPO1060";

    internal SpoMigrationAdoptionException(SpoMigrationAdoptionKind kind, string stream, string? foreignVersion = null, string? sourceName = null,
        SpoSchemaMismatchException? mismatch = null, Exception? innerException = null)
        : base(AbstractionsMessages.MigrationAdoption(kind, stream, foreignVersion, sourceName, mismatch?.Message), (Exception?)mismatch ?? innerException)
    {
        Kind = kind;
        Code = kind == SpoMigrationAdoptionKind.Mismatch ? MismatchCode : UnknownForeignVersionCode;
        Stream = stream;
        ForeignVersion = foreignVersion;
        Table = mismatch?.Table;
        Column = mismatch?.Column;
        MismatchKind = mismatch?.Kind;
    }

    /// <summary>The stable error code, one of the constants on this type.</summary>
    public string Code { get; }

    /// <summary>Why the database was not adopted.</summary>
    public SpoMigrationAdoptionKind Kind { get; }

    /// <summary>The stream whose baseline was checked.</summary>
    public string Stream { get; }

    /// <summary>The foreign version that was read, or null.</summary>
    public string? ForeignVersion { get; }

    /// <summary>For a mismatch: the first table that differs.</summary>
    public string? Table { get; }

    /// <summary>For a mismatch: the column, or null for a table-level difference.</summary>
    public string? Column { get; }

    /// <summary>For a mismatch: the kind of difference.</summary>
    public SpoSchemaMismatchKind? MismatchKind { get; }
}
