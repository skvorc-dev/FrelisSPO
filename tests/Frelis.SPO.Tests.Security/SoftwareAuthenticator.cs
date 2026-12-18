using System.Buffers.Binary;
using System.Buffers.Text;
using System.Formats.Cbor;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Frelis.SPO.Security;

namespace Frelis.SPO.Tests.Security;

// Owns the fixture key and signs real WebAuthn messages for the in-process relying party.
internal sealed class SoftwareAuthenticator : IDisposable
{
    internal static readonly Guid ModelId = Guid.Parse("e387dcc2-fd36-4f6b-b8a8-88e8aacdfe46");
    private readonly ECDsa key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    private readonly byte[] credential = RandomNumberGenerator.GetBytes(32);
    private byte[]? userHandle;

    internal string CredentialId => Base64Url.EncodeToString(credential);

    internal string Register(SpoPasskeyRequest request, string origin, uint counter = 0)
    {
        using var options = JsonDocument.Parse(request.OptionsJson);
        var root = options.RootElement;
        userHandle = Base64Url.DecodeFromChars(root.GetProperty("user").GetProperty("id").GetString()!);
        var clientData = ClientData(root, "webauthn.create", origin);
        var rp = root.GetProperty("rp").GetProperty("id").GetString()!;
        var publicKey = PublicKey();
        var authData = new byte[55 + credential.Length + publicKey.Length];
        WriteHeader(authData, rp, 0x45, counter);
        ModelId.TryWriteBytes(authData.AsSpan(37, 16), bigEndian: true, out _);
        BinaryPrimitives.WriteUInt16BigEndian(authData.AsSpan(53), (ushort)credential.Length);
        credential.CopyTo(authData.AsSpan(55));
        publicKey.CopyTo(authData.AsSpan(55 + credential.Length));

        var attestation = new CborWriter();
        attestation.WriteStartMap(3);
        attestation.WriteTextString("fmt");
        attestation.WriteTextString("none");
        attestation.WriteTextString("attStmt");
        attestation.WriteStartMap(0);
        attestation.WriteEndMap();
        attestation.WriteTextString("authData");
        attestation.WriteByteString(authData);
        attestation.WriteEndMap();
        return JsonSerializer.Serialize(new
        {
            id = CredentialId,
            rawId = CredentialId,
            type = "public-key",
            response = new
            {
                attestationObject = Base64Url.EncodeToString(attestation.Encode()),
                clientDataJSON = Base64Url.EncodeToString(clientData),
                transports = new[] { "internal" },
            },
            clientExtensionResults = new { },
        });
    }

    internal string Assert(SpoPasskeyRequest request, string origin, uint counter = 0, bool verified = true, string? relyingParty = null,
        byte[]? overrideHandle = null, bool includeHandle = true)
    {
        using var options = JsonDocument.Parse(request.OptionsJson);
        var root = options.RootElement;
        var clientData = ClientData(root, "webauthn.get", origin);
        var rp = relyingParty ?? root.GetProperty("rpId").GetString()!;
        var authData = new byte[37];
        WriteHeader(authData, rp, verified ? (byte)0x05 : (byte)0x01, counter);
        byte[] message = [.. authData, .. SHA256.HashData(clientData)];
        var signature = key.SignData(message, HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence);
        return JsonSerializer.Serialize(new
        {
            id = CredentialId,
            rawId = CredentialId,
            type = "public-key",
            response = new
            {
                authenticatorData = Base64Url.EncodeToString(authData),
                signature = Base64Url.EncodeToString(signature),
                clientDataJSON = Base64Url.EncodeToString(clientData),
                userHandle = includeHandle ? Base64Url.EncodeToString(overrideHandle ?? userHandle!) : null,
            },
            clientExtensionResults = new { },
        });
    }

    private byte[] PublicKey()
    {
        var parameters = key.ExportParameters(false);
        var cbor = new CborWriter();
        cbor.WriteStartMap(5);
        cbor.WriteInt32(1);
        cbor.WriteInt32(2);
        cbor.WriteInt32(3);
        cbor.WriteInt32(-7);
        cbor.WriteInt32(-1);
        cbor.WriteInt32(1);
        cbor.WriteInt32(-2);
        cbor.WriteByteString(parameters.Q.X!);
        cbor.WriteInt32(-3);
        cbor.WriteByteString(parameters.Q.Y!);
        cbor.WriteEndMap();
        return cbor.Encode();
    }

    private static byte[] ClientData(JsonElement options, string type, string origin) =>
        JsonSerializer.SerializeToUtf8Bytes(new { type, origin, challenge = options.GetProperty("challenge").GetString(), crossOrigin = false });

    private static void WriteHeader(Span<byte> data, string rp, byte flags, uint counter)
    {
        SHA256.HashData(Encoding.UTF8.GetBytes(rp), data);
        data[32] = flags;
        BinaryPrimitives.WriteUInt32BigEndian(data[33..], counter);
    }

    public void Dispose() => key.Dispose();
}
