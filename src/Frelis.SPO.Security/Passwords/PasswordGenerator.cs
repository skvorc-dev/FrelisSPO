using System.Security.Cryptography;

namespace Frelis.SPO.Security.Passwords;

internal static class PasswordGenerator
{
    private const string Uppercase = "ABCDEFGHIJKLMNOPQRSTUVWXYZ";
    private const string Lowercase = "abcdefghijklmnopqrstuvwxyz";
    private const string Digits = "0123456789";
    private const string Symbols = "!#$%&()*+,-./:;<=>?@[]^_{|}~";
    private const string Alphabet = Uppercase + Lowercase + Digits + Symbols;

    internal static string Create(SpoPasswordPolicy policy, int? length)
    {
        var required = new List<string>(4);
        if (policy.RequireUppercase)
            required.Add(Uppercase);
        if (policy.RequireLowercase)
            required.Add(Lowercase);
        if (policy.RequireDigit)
            required.Add(Digits);
        if (policy.RequireSymbol)
            required.Add(Symbols);
        var minimum = Math.Max(policy.MinimumLength, required.Count);
        var size = length ?? Math.Clamp(24, minimum, policy.MaximumLength);
        ArgumentOutOfRangeException.ThrowIfLessThan(size, minimum, nameof(length));
        ArgumentOutOfRangeException.ThrowIfGreaterThan(size, policy.MaximumLength, nameof(length));

        return string.Create(size, required, static (characters, groups) =>
        {
            var index = 0;
            foreach (var alphabet in groups)
                characters[index++] = Next(alphabet);

            for (; index < characters.Length; index++)
                characters[index] = Next(Alphabet);

            for (var position = characters.Length - 1; position > 0; position--)
            {
                var other = RandomNumberGenerator.GetInt32(position + 1);
                (characters[position], characters[other]) = (characters[other], characters[position]);
            }
        });
    }

    private static char Next(string alphabet) => alphabet[RandomNumberGenerator.GetInt32(alphabet.Length)];
}
