using Frelis.SPO.Core.Resources;

namespace Frelis.SPO.Core.Sql;

/// <summary>Validates provider-neutral unquoted SQL identifiers.</summary>
/// <remarks>Intentionally conservative. This is not a complete SQL compiler or permission check.</remarks>
public readonly record struct SqlIdentifier
{
    /// <summary>The validated, unquoted identifier text.</summary>
    /// <remarks>A default struct has no validated text. Construct the identifier from a nonempty name before using it.</remarks>
    public string Value { get; }

    /// <summary>Checks syntax only: ASCII letters, digits and underscore, not starting with a digit.</summary>
    /// <param name="value">The unquoted identifier text.</param>
    /// <exception cref="ArgumentNullException"><paramref name="value"/> is null.</exception>
    /// <exception cref="ArgumentException"><paramref name="value"/> is empty, whitespace, or contains invalid characters.</exception>
    public SqlIdentifier(string value) : this(value, int.MaxValue)
    {
    }

    /// <summary>Checks syntax and the provider's identifier length limit (<c>ISpoProvider.MaxIdentifierLength</c>, D-60).</summary>
    /// <param name="value">The unquoted identifier text.</param>
    /// <param name="maxLength">The maximum number of characters the provider permits.</param>
    /// <exception cref="ArgumentNullException"><paramref name="value"/> is null.</exception>
    /// <exception cref="ArgumentException"><paramref name="value"/> is empty or whitespace, has invalid syntax, or exceeds <paramref name="maxLength"/>.</exception>
    public SqlIdentifier(string value, int maxLength)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value);
        if (value.Length > maxLength || !(IsAsciiLetter(value[0]) || value[0] == '_'))
            throw new ArgumentException(CoreMessages.SqlIdentifierInvalid, nameof(value));
        foreach (var ch in value.AsSpan(1))
            if (!(IsAsciiLetter(ch) || char.IsAsciiDigit(ch) || ch == '_'))
                throw new ArgumentException(CoreMessages.SqlIdentifierInvalid, nameof(value));
        Value = value;
    }

    private static bool IsAsciiLetter(char value) => value is >= 'A' and <= 'Z' or >= 'a' and <= 'z';

    /// <summary>Returns the validated, unquoted identifier text.</summary>
    public override string ToString() => Value;
}
