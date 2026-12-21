using System.Buffers;
using System.Security.Cryptography;
using System.Text;

namespace Frelis.SPO.MiddleTier.Client;

/// <summary>A cache entry stores only a token digest and an owned, ordered company selection.</summary>
internal readonly struct RemoteCacheKey
{
    private readonly (Guid First, Guid Second) tokenDigest;
    private readonly Guid[] companyIds;

    private RemoteCacheKey((Guid First, Guid Second) tokenDigest, Guid[] companyIds)
    {
        this.tokenDigest = tokenDigest;
        this.companyIds = companyIds;
    }

    public static RemoteCacheKey Create(string? token, IReadOnlyList<Guid> companies) => new(Hash(token), [.. companies]);

    public bool Matches((Guid First, Guid Second) token, IReadOnlyList<Guid> companies)
    {
        if (tokenDigest != token || companyIds.Length != companies.Count)
            return false;
        for (var i = 0; i < companyIds.Length; i++)
            if (companyIds[i] != companies[i])
                return false;
        return true;
    }

    public static (Guid First, Guid Second) Hash(string? token)
    {
        var text = token ?? string.Empty;
        var count = Encoding.UTF8.GetByteCount(text);
        byte[]? rented = null;
        Span<byte> bytes = count <= 512 ? stackalloc byte[count] : (rented = ArrayPool<byte>.Shared.Rent(count)).AsSpan(0, count);
        try
        {
            Encoding.UTF8.GetBytes(text, bytes);
            Span<byte> digest = stackalloc byte[32];
            SHA256.HashData(bytes, digest);
            return (new Guid(digest[..16]), new Guid(digest[16..]));
        }
        finally
        {
            CryptographicOperations.ZeroMemory(bytes);
            if (rented is not null)
                ArrayPool<byte>.Shared.Return(rented);
        }
    }
}
