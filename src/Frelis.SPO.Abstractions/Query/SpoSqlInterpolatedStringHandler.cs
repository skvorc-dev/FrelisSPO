using System.Runtime.CompilerServices;
using Frelis.SPO.Abstractions.Resources;

namespace Frelis.SPO.Abstractions.Query;

/// <summary>
/// Turns an interpolated string into raw SQL text and parameters (D-136, card P1.F21.1; experimental, D-64): the literal parts are the SQL,
/// every <c>{hole}</c> is a parameter. Not meant to be created by hand; pass <c>$"…"</c> to <c>SqlQuery</c>.
/// </summary>
/// <remarks>
/// A hole is never text. The exceptions are a <see cref="SpoSqlIdentifier"/> (made by <see cref="SpoSql"/>, quoted by the provider) and a list,
/// which becomes one parameter per item. A format specifier or an alignment in a hole is an <see cref="ArgumentException"/>: it would turn
/// the value into text.
/// </remarks>
[InterpolatedStringHandler]
public ref struct SpoSqlInterpolatedStringHandler
{
    private readonly List<(string? Text, object? Value, bool IsHole)> parts;

    /// <summary>Called by the compiler.</summary>
    /// <param name="literalLength">The length of the literal parts.</param>
    /// <param name="formattedCount">The number of holes.</param>
    public SpoSqlInterpolatedStringHandler(int literalLength, int formattedCount)
    {
        _ = literalLength;
        parts = new(formattedCount * 2 + 1);
    }

    /// <summary>Called by the compiler for a literal part: SQL text written by the application.</summary>
    /// <param name="value">The literal.</param>
    public void AppendLiteral(string value) => parts.Add((value, null, false));

    /// <summary>Called by the compiler for a hole: the value becomes a parameter.</summary>
    /// <typeparam name="T">The type of the value.</typeparam>
    /// <param name="value">The value.</param>
    public void AppendFormatted<T>(T value) => parts.Add((null, value, true));

    /// <summary>A format specifier is refused: it would turn the value into text.</summary>
    /// <typeparam name="T">The type of the value.</typeparam>
    /// <param name="value">The value.</param>
    /// <param name="format">The specifier.</param>
    /// <exception cref="ArgumentException">Always.</exception>
    public void AppendFormatted<T>(T value, string? format) => throw new ArgumentException(AbstractionsMessages.SqlFormatNotAllowed, nameof(format));

    /// <summary>An alignment is refused: it would turn the value into text.</summary>
    /// <typeparam name="T">The type of the value.</typeparam>
    /// <param name="value">The value.</param>
    /// <param name="alignment">The alignment.</param>
    /// <exception cref="ArgumentException">Always.</exception>
    public void AppendFormatted<T>(T value, int alignment) => throw new ArgumentException(AbstractionsMessages.SqlFormatNotAllowed, nameof(alignment));

    /// <summary>An alignment and a format are refused.</summary>
    /// <typeparam name="T">The type of the value.</typeparam>
    /// <param name="value">The value.</param>
    /// <param name="alignment">The alignment.</param>
    /// <param name="format">The specifier.</param>
    /// <exception cref="ArgumentException">Always.</exception>
    public void AppendFormatted<T>(T value, int alignment, string? format) => throw new ArgumentException(AbstractionsMessages.SqlFormatNotAllowed, nameof(format));

    internal readonly IReadOnlyList<(string? Text, object? Value, bool IsHole)> Parts => parts;
}
