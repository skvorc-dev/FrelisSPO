using Frelis.SPO.Abstractions.Audit;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;

namespace Frelis.SPO.Security;

internal enum ChallengePurpose
{
    PasswordChange = 1,
    SecondFactor = 2,
    Enrollment = 3,
    PasskeyRegistration = 4,
    PasskeyDiscoverable = 5,
    PasskeySecondFactor = 6,
}

[SpoEntity("96d87ade-2553-4afd-ad75-71f7867d42db", Table = "spo_security_challenge"), SpoSoftDelete(false), SpoSecurityRelevant, SpoAudit(SpoAuditLevel.Basic)]
[SpoIndex(nameof(TokenHash), Unique = true)]
[SpoIndex(nameof(Purpose), nameof(ExpiresUtc))]
internal sealed partial class SpoSecurityChallenge : SPOBaseObject
{
    [SpoField(1), SpoAssociation("SpoSecurityChallenge-User")]
    public partial SpoUser? User { get; set; }
    [SpoKeyOf(nameof(User))]
    public partial Guid? UserId { get; }

    [SpoField(2), SpoMaxLength(64), SpoAuditExclude, SpoExportExclude]
    internal string TokenHash { get => GetPropertyValue(nameof(TokenHash), ref field); set => SetPropertyValue(nameof(TokenHash), ref field, value); } = "";

    [SpoField(3)]
    public ChallengePurpose Purpose { get => field; set => SetPropertyValue(nameof(Purpose), ref field, value); }

    [SpoField(4), SpoAuditExclude, SpoExportExclude]
    internal Guid SecurityStamp { get => GetPropertyValue(nameof(SecurityStamp), ref field); set => SetPropertyValue(nameof(SecurityStamp), ref field, value); }

    [SpoField(5)]
    public DateTime ExpiresUtc { get => field; set => SetPropertyValue(nameof(ExpiresUtc), ref field, value); }

    [SpoField(6)]
    public DateTime? UsedUtc { get => field; set => SetPropertyValue(nameof(UsedUtc), ref field, value); }

    [SpoField(7)]
    public int FailedAttempts { get => field; set => SetPropertyValue(nameof(FailedAttempts), ref field, value); }

    [SpoField(8)]
    public bool? SecondFactorSatisfied { get => field; set => SetPropertyValue(nameof(SecondFactorSatisfied), ref field, value); }

    [SpoField(9)]
    public bool? VerifiedExternal { get => field; set => SetPropertyValue(nameof(VerifiedExternal), ref field, value); }

    [SpoField(10), SpoAuditExclude, SpoExportExclude, SpoSecret]
    public string? PasskeyOptionsJson { get => GetPropertyValue(nameof(PasskeyOptionsJson), ref field); set => SetPropertyValue(nameof(PasskeyOptionsJson), ref field, value); }

    [SpoField(11)]
    public Guid? ParentChallengeId { get => field; set => SetPropertyValue(nameof(ParentChallengeId), ref field, value); }
    [SpoField(12), SpoMaxLength(64), SpoAuditExclude, SpoExportExclude]
    internal string? SourceBucketHash { get => GetPropertyValue(nameof(SourceBucketHash), ref field); set => SetPropertyValue(nameof(SourceBucketHash), ref field, value); }
}
