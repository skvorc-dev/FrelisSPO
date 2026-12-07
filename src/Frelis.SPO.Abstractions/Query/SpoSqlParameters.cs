using Frelis.SPO.Abstractions.Resources;

namespace Frelis.SPO.Abstractions.Query;

/// <summary>Named values for raw SQL that is built at run time (D-136, card P1.F21.1; experimental, D-64).</summary>
/// <remarks>
/// The SQL text names a value as <c>@name</c> outside of literals and comments; the value travels as a parameter and never becomes text.
/// A name used in the text without a value, or a value the text does not use, is an error before the statement runs.
/// </remarks>
public sealed class SpoSqlParameters
{
    private readonly List<(string Name, object? Value)> values = [];

    /// <summary>Adds a value.</summary>
    /// <param name="name">ASCII letters, digits and underscore, not starting with a digit, at most 64 characters; each name once, compared exactly.</param>
    /// <param name="value">The value: a number, text, <see cref="Guid"/>, date or time, <see cref="bool"/>, bytes, an enum, a list of those, or null.</param>
    /// <returns>This object.</returns>
    /// <exception cref="ArgumentException">The name is not valid or is already used.</exception>
    public SpoSqlParameters Add(string name, object? value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        if (name.Length > 64 || !(IsLetter(name[0]) || name[0] == '_') || name.AsSpan(1).ContainsAnyExcept(Allowed))
            throw new ArgumentException(AbstractionsMessages.SqlParameterNameInvalid, nameof(name));
        if (values.Any(v => string.Equals(v.Name, name, StringComparison.Ordinal)))
            throw new ArgumentException(AbstractionsMessages.SqlParameterNameInvalid, nameof(name));
        values.Add((name, value));
        return this;
    }

    internal IReadOnlyList<(string Name, object? Value)> Values => values;

    private static readonly System.Buffers.SearchValues<char> Allowed =
        System.Buffers.SearchValues.Create("abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789_");

    private static bool IsLetter(char value) => value is >= 'A' and <= 'Z' or >= 'a' and <= 'z';
}
