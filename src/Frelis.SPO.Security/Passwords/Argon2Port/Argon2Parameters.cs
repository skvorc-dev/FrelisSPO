namespace Frelis.SPO.Security.Passwords.Argon2Port;

// The source port uses only the Argon2id variant and version 1.3. More than one lane is retained for RFC test vectors.
internal sealed record Argon2Parameters(int Memory, int Iterations, int Parallelism, byte[] Salt, byte[]? Secret = null, byte[]? Additional = null)
{
    internal const int Argon2d = 0x00;
    internal const int Argon2i = 0x01;
    internal const int Argon2id = 0x02;
    internal const int Version10 = 0x10;
    internal const int Version13 = 0x13;

    internal int Type { get; } = Argon2id;
    internal int Version { get; } = Version13;
}
