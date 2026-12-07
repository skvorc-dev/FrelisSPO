using Frelis.SPO.Core.Resources;

namespace Frelis.SPO.Core.Sql;

/// <summary>Validates provider-neutral unquoted SQL identifiers.</summary>
/// <remarks>Intentionally conservative. This is not a complete SQL compiler or permission check.</remarks>
public readonly record struct SqlIdentifier
{
    public string Value { get; }

    /// <summary>Checks syntax only: ASCII letters, digits and underscore, not starting with a digit.</summary>
    public SqlIdentifier(string value) : this(value, int.MaxValue)
    {
    }

    /// <summary>Checks syntax and the provider's identifier length limit (<c>ISpoProvider.MaxIdentifierLength</c>, D-60).</summary>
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

    public override string ToString() => Value;
}
