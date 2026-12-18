using Frelis.SPO.Abstractions.Audit;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;

namespace Frelis.SPO.Security;

[SpoEntity("42b7a3d4-9b96-48ac-82bb-b68a48ffcc66", Table = "spo_passkey"), SpoSoftDelete(false), SpoSecurityRelevant, SpoAudit(SpoAuditLevel.Basic)]
[SpoIndex(nameof(CredentialDigest), Unique = true)]
internal sealed partial class SpoPasskey : SPOBaseObject
{
    [SpoField(1), SpoAssociation("SpoPasskey-User")]
    public partial SpoUser User { get; set; }
    [SpoKeyOf(nameof(User))]
    public partial Guid UserId { get; }

    [SpoField(2), SpoMaxLength(64), SpoAuditExclude, SpoExportExclude, SpoSecret]
    public string CredentialDigest { get => GetPropertyValue(nameof(CredentialDigest), ref field); set => SetPropertyValue(nameof(CredentialDigest), ref field, value); } = "";

    [SpoField(3), SpoAuditExclude, SpoExportExclude, SpoSecret]
    public byte[] CredentialId { get => GetPropertyValue(nameof(CredentialId), ref field); set => SetPropertyValue(nameof(CredentialId), ref field, value); } = [];

    [SpoField(4), SpoAuditExclude, SpoExportExclude]
    public byte[] PublicKey { get => GetPropertyValue(nameof(PublicKey), ref field); set => SetPropertyValue(nameof(PublicKey), ref field, value); } = [];

    [SpoField(5)]
    public Guid AuthenticatorModelId { get => field; set => SetPropertyValue(nameof(AuthenticatorModelId), ref field, value); }

    [SpoField(6)]
    public long SignatureCounter { get => field; set => SetPropertyValue(nameof(SignatureCounter), ref field, value); }

    // The typed event goes in the transaction of the registration it records: a failed event write rolls the credential back.
    protected override void OnSavingServer(SpoSavingContext save) => Stage(save);

    protected override ValueTask OnSavingServerAsync(SpoSavingContext save)
    {
        Stage(save);
        return ValueTask.CompletedTask;
    }

    private void Stage(SpoSavingContext save)
    {
        ArgumentNullException.ThrowIfNull(save);
        if (save.IsNew && User is { } user)
            save.Space.Audit.StageSecurityEvent(SpoAuditKind.PasskeyRegistered, this, user);
    }
}
