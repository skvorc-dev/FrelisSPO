namespace Frelis.SPO.Core.Sql;

/// <summary>
/// The shape of a statement as bytes (D-118 (2), card P1.F6b.1): every input that changes the SQL text, never a value. Two keys are equal
/// only when all their bytes are equal; the hash only picks the bucket.
/// </summary>
/// <remarks>
/// A cache hit therefore needs the whole key to match: a hash collision between different shapes is a miss, never a wrong statement. Keys
/// are immutable and are made by <see cref="StatementShapeKeyBuilder"/>.
/// </remarks>
internal sealed class StatementShapeKey : IEquatable<StatementShapeKey>
{
    private readonly byte[] bytes;
    private readonly int hash;

    internal StatementShapeKey(byte[] bytes, int? forcedHash = null)
    {
        this.bytes = bytes;
        hash = forcedHash ?? ComputeHash(bytes);
    }

    /// <summary>The key's bytes; for tests and diagnostics.</summary>
    public ReadOnlySpan<byte> Bytes => bytes;

    /// <summary>
    /// A key of a translation plan: the kind and the shape text, then the bytes of the scope's shape that the model computed once
    /// (<see cref="StatementShapeKeyBuilder.TryBuildBytes"/>). One allocation for the bytes.
    /// </summary>
    internal static StatementShapeKey Compose(string kind, string shape, byte[] scope)
    {
        var encoding = System.Text.Encoding.UTF8;
        var bytes = new byte[encoding.GetByteCount(kind) + encoding.GetByteCount(shape) + 1 + scope.Length];
        var at = encoding.GetBytes(kind, bytes);
        at += encoding.GetBytes(shape, bytes.AsSpan(at));
        bytes[at++] = 0;
        scope.CopyTo(bytes, at);
        return new StatementShapeKey(bytes);
    }

    /// <summary>A key with the same bytes and the given hash: only a test uses it, to prove that equal hashes with different bytes are no hit.</summary>
    internal StatementShapeKey WithHash(int forced) => new(bytes, forced);

    public bool Equals(StatementShapeKey? other) => other is not null && (ReferenceEquals(this, other) || bytes.AsSpan().SequenceEqual(other.bytes));

    public override bool Equals(object? obj) => obj is StatementShapeKey other && Equals(other);

    public override int GetHashCode() => hash;

    private static int ComputeHash(ReadOnlySpan<byte> data)
    {
        var code = new HashCode();
        code.AddBytes(data);
        return code.ToHashCode();
    }
}
