// SPDX-License-Identifier: MIT
// Copyright (c) 2026 FrankenSPO contributors. See LICENSE in the repository root.
// Contributed by the copyright holder under MIT, 2026-11-16, from a consumer project of the same owner.

using System.Text;
using Microsoft.Data.Sqlite;
using Frelis.SPO.Core.Text;

namespace Frelis.SPO.Provider.SQLite.Text;

/// <summary>
/// The text rules SQLite lacks (D-154): the Unicode collations, the culture collations a model declares, and a Unicode lower-case function.
/// </summary>
/// <remarks>
/// SQLite itself compares text byte by byte and folds the case of ASCII letters only, so "Čarobnjak" would sort after "Zorro" and
/// "ČOKOLADA" would not equal "čokolada". The provider registers these on every connection it opens and on an application's connection
/// before its first use; a tool that opens the file without them can read the tables but cannot write to an index that uses one.
/// </remarks>
internal static class SqliteText
{
    /// <summary>The SQL function that lower-cases any letter, not only ASCII ones, the same way on every machine.</summary>
    public const string LowerFunction = "spo_lower";
    internal const string UpperFunction = "spo_upper";
    internal const string Utf16LengthFunction = "spo_utf16_length";

    private static readonly Func<string?, string?> Lower = TextCollation.ToLower;
    private static readonly Func<string?, string?> Upper = static text => text?.ToUpperInvariant();
    private static readonly Func<string?, int?> Utf16Length = static text => text?.Length;

    /// <summary>
    /// The arguments that hand a text to the functions whole: its bytes, and those of <c>'a'</c>, which tell the database's encoding.
    /// The one-argument functions stay for views created before this form; they end a text at a NUL character.
    /// </summary>
    internal static string Bytes(string operand) => $"CAST({operand} AS BLOB), CAST('a' AS BLOB)";

    // A database is UTF-8 unless whoever created it chose UTF-16.
    private static Encoding EncodingOf(byte[] a) => a.Length == 1 ? Encoding.UTF8 : a[0] == 0 ? Encoding.BigEndianUnicode : Encoding.Unicode;

    // SQLite takes a text result only up to a NUL character, so a text with one goes back as its bytes, which the statement casts to TEXT.
    private static object? Result(string? text, Encoding encoding) =>
        text is not null && text.Contains('\0') ? encoding.GetBytes(text) : text;

    private static readonly Func<byte[]?, byte[], object?> LowerBytes = static (value, a) =>
        value is null ? null : Result(TextCollation.ToLower(EncodingOf(a).GetString(value)), EncodingOf(a));

    private static readonly Func<byte[]?, byte[], object?> UpperBytes = static (value, a) =>
        value is null ? null : Result(EncodingOf(a).GetString(value).ToUpperInvariant(), EncodingOf(a));

    private static readonly Func<byte[]?, byte[], int?> Utf16LengthBytes = static (value, a) =>
        value is null ? null : EncodingOf(a).GetCharCount(value);

    /// <summary>The collations every connection gets: the general Unicode order, case-sensitive and ignoring case.</summary>
    /// <remarks>Null only under invariant globalization, where no FrankenSPO collation is registered and a model that declares one is refused.</remarks>
    internal static IReadOnlyList<TextCollation>? Defaults { get; } = DefaultsOf(TextCollation.InvariantGlobalization);

    private static TextCollation[]? DefaultsOf(bool invariantGlobalization) =>
        TextCollation.TryResolve(Abstractions.Metadata.SpoCollationAttribute.Unicode, ignoreCase: false, invariantGlobalization) is { } unicode
        && TextCollation.TryResolve(Abstractions.Metadata.SpoCollationAttribute.Unicode, ignoreCase: true, invariantGlobalization) is { } unicodeIgnoringCase
            ? [unicode, unicodeIgnoringCase]
            : null;

    /// <summary>Registers the text functions, the default collations and <paramref name="declared"/> on an open connection.</summary>
    /// <param name="connection">An open connection.</param>
    /// <param name="declared">The culture collations the provider's models declared.</param>
    public static void Register(SqliteConnection connection, IEnumerable<TextCollation> declared)
    {
        connection.CreateFunction<string?, string?>(LowerFunction, Lower, isDeterministic: true);
        connection.CreateFunction<string?, string?>(UpperFunction, Upper, isDeterministic: true);
        connection.CreateFunction<string?, int?>(Utf16LengthFunction, Utf16Length, isDeterministic: true);
        connection.CreateFunction(LowerFunction, LowerBytes, isDeterministic: true);
        connection.CreateFunction(UpperFunction, UpperBytes, isDeterministic: true);
        connection.CreateFunction(Utf16LengthFunction, Utf16LengthBytes, isDeterministic: true);
        if (Defaults is { } defaults)
            foreach (var collation in defaults)
                connection.CreateCollation(collation.SqlName, collation.Comparison);
        foreach (var collation in declared)
            connection.CreateCollation(collation.SqlName, collation.Comparison);
    }
}
