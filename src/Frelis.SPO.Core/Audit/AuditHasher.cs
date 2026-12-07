using System.Security.Cryptography;

namespace Frelis.SPO.Core.Audit;

/// <summary>Computes the SHA-256 <c>entry_hash</c> over an audit entry's canonical serialization (D-92, card P1.F15.12).</summary>
internal static class AuditHasher
{
    /// <summary>Computes the 32-byte SHA-256 hash of <paramref name="entry"/> and its <paramref name="values"/>.</summary>
    internal static byte[] ComputeEntryHash(in AuditCanonicalWriter.EntryInput entry, IReadOnlyList<AuditValueRecord>? values) =>
        SHA256.HashData(AuditCanonicalWriter.Serialize(in entry, values));
}
