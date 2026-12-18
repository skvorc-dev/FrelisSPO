using System.Formats.Asn1;
using System.Formats.Cbor;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using Fido2NetLib;
using Fido2NetLib.Exceptions;
using Fido2NetLib.Objects;
using Fido2NetLib.Serialization;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Core.Query;

namespace Frelis.SPO.Security;

internal sealed class PasskeyService(PasskeyOptions settings)
{
    internal const int MaximumCredentials = 16;
    private const int MaximumResponseLength = 128 * 1024;
    private const int MaximumCredentialIdLength = 1023;
    private const int MaximumClientDataLength = 8192;
    private const int MaximumAssertionDataLength = 16 * 1024;
    private readonly Fido2Configuration configuration = settings.CreateConfiguration();

    internal enum Check
    {
        Rejected,
        Accepted,
        CloneSuspected,
    }

    internal static async Task<PublicKeyCredentialDescriptor[]> DescriptorsAsync(ISpoObjectSpace space, Guid userId, CancellationToken ct)
    {
        var ids = await space.Query<SpoPasskey>().Where(row => row.UserId == userId).OrderBy(row => row.Id)
            .Take(MaximumCredentials).Select(row => row.CredentialId).ToListAsync(ct).ConfigureAwait(false);
        return ids.Select(id => new PublicKeyCredentialDescriptor(id)).ToArray();
    }

    internal string CreateRegistrationOptions(SpoUser user, PublicKeyCredentialDescriptor[] existing) =>
        new Fido2(configuration).RequestNewCredential(new RequestNewCredentialParams
        {
            User = new Fido2User { Id = Handle(user.Id), Name = user.UserName, DisplayName = user.UserName },
            AuthenticatorSelection = new AuthenticatorSelection
            {
                ResidentKey = ResidentKeyRequirement.Required,
                UserVerification = UserVerificationRequirement.Required,
            },
            AttestationPreference = AttestationConveyancePreference.None,
            ExcludeCredentials = existing,
        }).ToJson();

    internal string CreateAssertionOptions(PublicKeyCredentialDescriptor[]? existing = null) =>
        new Fido2(configuration).GetAssertionOptions(new GetAssertionOptionsParams
        {
            AllowedCredentials = existing ?? [],
            UserVerification = existing is null ? UserVerificationRequirement.Required : UserVerificationRequirement.Preferred,
        }).ToJson();

    internal async Task<RegisteredPublicKeyCredential?> RegisterAsync(ISpoObjectSpace space, string options, string response, CancellationToken ct)
    {
        if (response.Length is < 1 or > MaximumResponseLength)
            return null;
        try
        {
            var raw = JsonSerializer.Deserialize(response, PasskeyJsonContext.Default.AuthenticatorAttestationRawResponse);
            if (raw?.Response is null || !ValidId(raw.RawId) || !ValidClientData(raw.Response.ClientDataJson))
                return null;

            var attestation = AuthenticatorAttestationResponse.Parse(raw);
            if (attestation.AttestationObject.Fmt != "none" || !settings.Origins.Contains(attestation.Origin))
                return null;
            return await attestation.VerifyAsync(CredentialCreateOptions.FromJson(options), configuration,
                async (candidate, token) => ValidId(candidate.CredentialId)
                    && await FindAsync(space, candidate.CredentialId, token).ConfigureAwait(false) is null,
                metadataService: null, requestTokenBindingId: null, ct).ConfigureAwait(false);
        }
        catch (Exception error) when (IsRejectedInput(error))
        {
            return null;
        }
    }

    internal static AuthenticatorAssertionRawResponse? ReadAssertion(string response)
    {
        if (response.Length is < 1 or > MaximumResponseLength)
            return null;
        try
        {
            var raw = JsonSerializer.Deserialize(response, FidoModelSerializerContext.Default.AuthenticatorAssertionRawResponse);
            if (raw?.Response is not { AuthenticatorData.Length: >= 37 and <= MaximumAssertionDataLength, Signature.Length: > 0 and <= 1024 }
                || !ValidId(raw.RawId) || !ValidClientData(raw.Response.ClientDataJson))
                return null;
            return raw;
        }
        catch (Exception error) when (IsRejectedInput(error))
        {
            return null;
        }
    }

    internal async Task<Check> VerifyAsync(string options, AuthenticatorAssertionRawResponse response, SpoPasskey passkey, bool discoverable,
        CancellationToken ct)
    {
        if (!CryptographicOperations.FixedTimeEquals(passkey.CredentialId, response.RawId)
            || (discoverable && response.Response.UserHandle is null))
            return Check.Rejected;
        var handle = Handle(passkey.UserId);
        try
        {
            var assertion = AuthenticatorAssertionResponse.Parse(response);
            if (!settings.Origins.Contains(assertion.Origin))
                return Check.Rejected;
            var result = await assertion.VerifyAsync(AssertionOptions.FromJson(options), configuration,
                passkey.PublicKey, checked((uint)passkey.SignatureCounter),
                (owner, _) => Task.FromResult(CryptographicOperations.FixedTimeEquals(handle, owner.UserHandle)),
                metadataService: null, requestTokenBindingId: null, ct).ConfigureAwait(false);
            passkey.SignatureCounter = result.SignCount;
            return Check.Accepted;
        }
        catch (Fido2VerificationException error) when (error.Code == Fido2ErrorCode.InvalidSignCount)
        {
            // The library checks the counter after verifying the signature.
            return Check.CloneSuspected;
        }
        catch (Exception error) when (IsRejectedInput(error))
        {
            return Check.Rejected;
        }
    }

    internal static Task<SpoPasskey?> FindAsync(ISpoObjectSpace space, byte[] credentialId, CancellationToken ct)
    {
        var digest = Digest(credentialId);
        return space.Query<SpoPasskey>().Where(row => row.CredentialDigest == digest).FirstOrDefaultAsync(ct);
    }

    internal static string Digest(byte[] credentialId) => Convert.ToHexString(SHA256.HashData(credentialId));

    private static byte[] Handle(Guid userId) => userId.ToByteArray(bigEndian: true);

    private static bool ValidId(byte[]? id) => id is { Length: > 0 and <= MaximumCredentialIdLength };

    private static bool ValidClientData(byte[]? data) => data is { Length: > 0 and <= MaximumClientDataLength };

    private static bool IsRejectedInput(Exception error) =>
        error is Fido2VerificationException or JsonException or FormatException or ArgumentException or CryptographicException
            or CborContentException or AsnContentException or InvalidOperationException or NotSupportedException or OverflowException or IndexOutOfRangeException;
}

[JsonSerializable(typeof(AuthenticatorAttestationRawResponse))]
internal sealed partial class PasskeyJsonContext : JsonSerializerContext;
