namespace Frelis.SPO.Provider.SqlServer;

/// <summary>
/// Converts a <see cref="Guid"/> between its .NET value and the form FrankenSPO stores in a SQL Server <c>uniqueidentifier</c> column.
/// For people who query the database by hand, or load data into it with another tool.
/// </summary>
/// <remarks>
/// <para>SQL Server compares a <c>uniqueidentifier</c> by its byte groups from the last to the first. FrankenSPO therefore stores the
/// bytes in a fixed, reversible arrangement, so that the server's order is the order of the Guid's text: a version-7 Guid, which
/// starts with its time, is stored in time order, and <c>ORDER BY</c> gives the same order as on PostgreSQL and SQLite.</para>
/// <para>The arrangement moves bytes only; no information is lost and every Guid has exactly one stored form. A stored value read
/// with another tool looks like another Guid: pass it to <see cref="FromStored"/> to get the application's value, and pass an
/// application value to <see cref="ToStored"/> before you compare it with a column.</para>
/// <para>Experimental (D-64).</para>
/// </remarks>
public static class SqlServerGuids
{
    // Where each byte of the Guid's big-endian form (the order of its text) goes in the stored 16 bytes: the positions SQL Server
    // compares first take the first bytes. The server compares positions 10 to 15, then 8 and 9, 6 and 7, 4 and 5, 0 to 3.
    private static ReadOnlySpan<byte> Positions => [10, 11, 12, 13, 14, 15, 8, 9, 6, 7, 4, 5, 0, 1, 2, 3];

    /// <summary>The value as it is stored in a <c>uniqueidentifier</c> column.</summary>
    /// <param name="value">The application's Guid.</param>
    /// <returns>The stored form, to pass to the driver or to write as a literal.</returns>
    public static Guid ToStored(Guid value)
    {
        Span<byte> text = stackalloc byte[16];
        Span<byte> stored = stackalloc byte[16];
        value.TryWriteBytes(text, bigEndian: true, out _);
        var positions = Positions;
        for (var i = 0; i < 16; i++)
            stored[positions[i]] = text[i];
        return new Guid(stored);
    }

    /// <summary>The application's Guid for a value read from a <c>uniqueidentifier</c> column.</summary>
    /// <param name="stored">The value as the driver returns it.</param>
    /// <returns>The application's Guid.</returns>
    public static Guid FromStored(Guid stored)
    {
        Span<byte> bytes = stackalloc byte[16];
        Span<byte> text = stackalloc byte[16];
        stored.TryWriteBytes(bytes);
        var positions = Positions;
        for (var i = 0; i < 16; i++)
            text[i] = bytes[positions[i]];
        return new Guid(text, bigEndian: true);
    }
}
