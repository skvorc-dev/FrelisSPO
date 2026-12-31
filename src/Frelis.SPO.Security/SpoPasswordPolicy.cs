using System.Buffers;
using System.Text;
using Frelis.SPO.Security.Passwords;

namespace Frelis.SPO.Security;

/// <summary>Defines the code-level floor for passwords in a built-in security model.</summary>
/// <remarks>Lengths count Unicode scalar values. A tenant can further restrict the length or require additional character classes.</remarks>
public sealed class SpoPasswordPolicy
{
    internal const int MinimumSupportedLength = 8;
    internal const int MinimumAllowedMaximumLength = 64;
    internal const int MaximumSupportedLength = 128;

    /// <summary>Allows 15 through 128 characters and leaves character class requirements to the application.</summary>
    public static SpoPasswordPolicy Default { get; } = new();

    /// <summary>Creates a password policy with explicit length and character requirements.</summary>
    /// <param name="minimumLength">The minimum number of Unicode scalar values.</param>
    /// <param name="maximumLength">The maximum number of Unicode scalar values.</param>
    /// <param name="requireUppercase">True requires at least one uppercase letter.</param>
    /// <param name="requireLowercase">True requires at least one lowercase letter.</param>
    /// <param name="requireDigit">True requires at least one decimal digit.</param>
    /// <param name="requireSymbol">True requires at least one punctuation or symbol character.</param>
    public SpoPasswordPolicy(int minimumLength = 15, int maximumLength = MaximumSupportedLength, bool requireUppercase = false,
        bool requireLowercase = false, bool requireDigit = false, bool requireSymbol = false)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(minimumLength, MinimumSupportedLength);
        ArgumentOutOfRangeException.ThrowIfLessThan(maximumLength, Math.Max(minimumLength, MinimumAllowedMaximumLength));
        ArgumentOutOfRangeException.ThrowIfGreaterThan(maximumLength, MaximumSupportedLength);
        var requiredCount = (requireUppercase ? 1 : 0) + (requireLowercase ? 1 : 0) + (requireDigit ? 1 : 0) + (requireSymbol ? 1 : 0);
        ArgumentOutOfRangeException.ThrowIfLessThan(maximumLength, requiredCount);
        MinimumLength = minimumLength;
        MaximumLength = maximumLength;
        RequireUppercase = requireUppercase;
        RequireLowercase = requireLowercase;
        RequireDigit = requireDigit;
        RequireSymbol = requireSymbol;
    }

    /// <summary>The minimum allowed number of characters.</summary>
    public int MinimumLength { get; }
    /// <summary>The maximum allowed number of characters.</summary>
    public int MaximumLength { get; }
    /// <summary>Whether the password must contain an uppercase letter.</summary>
    public bool RequireUppercase { get; }
    /// <summary>Whether the password must contain a lowercase letter.</summary>
    public bool RequireLowercase { get; }
    /// <summary>Whether the password must contain a decimal digit.</summary>
    public bool RequireDigit { get; }
    /// <summary>Whether the password must contain a punctuation or symbol character.</summary>
    public bool RequireSymbol { get; }

    /// <summary>Returns whether the password satisfies this policy.</summary>
    /// <param name="password">The password to validate against this policy.</param>
    public bool CheckPolicy(string password)
    {
        ArgumentNullException.ThrowIfNull(password);
        var remaining = password.AsSpan();
        var length = 0;
        var upper = false;
        var lower = false;
        var digit = false;
        var symbol = false;
        while (!remaining.IsEmpty)
        {
            if (++length > MaximumLength || Rune.DecodeFromUtf16(remaining, out var character, out var consumed) != OperationStatus.Done)
                return false;

            upper |= Rune.IsUpper(character);
            lower |= Rune.IsLower(character);
            digit |= Rune.IsDigit(character);
            symbol |= Rune.IsPunctuation(character) || Rune.IsSymbol(character);
            remaining = remaining[consumed..];
        }

        return length >= MinimumLength && (!RequireUppercase || upper) && (!RequireLowercase || lower)
            && (!RequireDigit || digit) && (!RequireSymbol || symbol);
    }

    /// <summary>Generates a random password that satisfies this policy. The default length targets 24 characters within the policy limits.</summary>
    /// <param name="length">The requested length, or null for the default length within the policy limits.</param>
    public string GeneratePassword(int? length = null) => PasswordGenerator.Create(this, length);

    internal bool IsAtLeastAsStrictAs(SpoPasswordPolicy floor) =>
        MinimumLength >= floor.MinimumLength && MaximumLength <= floor.MaximumLength
        && (!floor.RequireUppercase || RequireUppercase) && (!floor.RequireLowercase || RequireLowercase)
        && (!floor.RequireDigit || RequireDigit) && (!floor.RequireSymbol || RequireSymbol);

    internal static bool CanEncode(string password)
    {
        var remaining = password.AsSpan();
        var length = 0;
        while (!remaining.IsEmpty)
        {
            if (++length > MaximumSupportedLength || Rune.DecodeFromUtf16(remaining, out _, out var consumed) != OperationStatus.Done)
                return false;
            remaining = remaining[consumed..];
        }
        return password is not null;
    }
}
