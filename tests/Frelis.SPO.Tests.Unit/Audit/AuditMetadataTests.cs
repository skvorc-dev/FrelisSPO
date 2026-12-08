using Frelis.SPO.Abstractions.Audit;
using Frelis.SPO.Abstractions.Data;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.Providers;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Audit;
using Frelis.SPO.Core.Model;
using Xunit;

namespace Frelis.SPO.Tests.Unit.Audit;

[SpoEntity("7a1b2c3d-4e5f-4a6b-8c7d-000000001501")]
public sealed partial class AuditDefaultEntity : SPOBaseObject
{
    [SpoField(1)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";
    [SpoField(2), SpoAuditMask] public string Card { get => field; set => SetPropertyValue(nameof(Card), ref field, value); } = "";
    [SpoField(3), SpoAuditExclude] public string Token { get => field; set => SetPropertyValue(nameof(Token), ref field, value); } = "";
    [SpoField(4)] public byte[] Payload { get => field; set => SetPropertyValue(nameof(Payload), ref field, value); } = [];
    [SpoField(5), SpoAuditMask] public byte[] MaskedBlob { get => field; set => SetPropertyValue(nameof(MaskedBlob), ref field, value); } = [];
}

[SpoEntity("7a1b2c3d-4e5f-4a6b-8c7d-000000001502"), SpoAudit(SpoAuditLevel.Reads)]
public sealed partial class AuditUpEntity : SPOBaseObject
{
    [SpoField(1)] public string Title { get => field; set => SetPropertyValue(nameof(Title), ref field, value); } = "";
}

[SpoEntity("7a1b2c3d-4e5f-4a6b-8c7d-000000001503"), SpoAudit(SpoAuditLevel.Basic)]
public sealed partial class AuditDownEntity : SPOBaseObject
{
    [SpoField(1)] public string Note { get => field; set => SetPropertyValue(nameof(Note), ref field, value); } = "";
}

[SpoNonPersistent]
public sealed partial class AuditNonPersistentEntity : SPOBaseObject
{
    [SpoField(1)] public string Temp { get => field; set => SetPropertyValue(nameof(Temp), ref field, value); } = "";
}

public sealed class AuditUnitModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities =>
    [
        AuditDefaultEntity.SpoMetadata,
        AuditUpEntity.SpoMetadata,
        AuditDownEntity.SpoMetadata,
        AuditNonPersistentEntity.SpoMetadata,
    ];
}

/// <summary>Unit tests for audit level resolution, treatment precedence, options, and SealLag activation check (card P1.F15.1).</summary>
public sealed class AuditMetadataTests
{
    [Fact]
    public void LevelResolutionRespectsModelDefaultClassOverrideUpAndDownAndNeverBelowBasic()
    {
        Assert.Equal(SpoAuditLevel.Values, AuditResolution.ResolveLevel(AuditDefaultEntity.SpoMetadata, SpoAuditLevel.Values));
        Assert.Equal(SpoAuditLevel.Reads, AuditResolution.ResolveLevel(AuditUpEntity.SpoMetadata, SpoAuditLevel.Changes));
        Assert.Equal(SpoAuditLevel.Basic, AuditResolution.ResolveLevel(AuditDownEntity.SpoMetadata, SpoAuditLevel.Reads));
        Assert.Equal(SpoAuditLevel.Basic, AuditResolution.ResolveLevel(AuditDefaultEntity.SpoMetadata, (SpoAuditLevel)(-1)));
        Assert.Equal(SpoAuditLevel.Basic, AuditResolution.ResolveLevel(AuditNonPersistentEntity.SpoMetadata, SpoAuditLevel.Reads));
    }

    [Fact]
    public void TreatmentResolutionFollowsPrecedenceForEveryCombination()
    {
        // Plain text
        var plain = new PropertyMetadata(1, "Name", typeof(string), false);
        Assert.Equal(SpoAuditTreatment.Plain, AuditResolution.ResolveTreatment(plain));

        // Big value without markers -> Hash
        var big = new PropertyMetadata(2, "Data", typeof(byte[]), false);
        Assert.Equal(SpoAuditTreatment.Hash, AuditResolution.ResolveTreatment(big));

        // Mask on scalar -> Mask; Mask on big value -> Mask beats Hash
        var masked = new PropertyMetadata(3, "Card", typeof(string), false) { AuditTreatment = SpoAuditTreatment.Mask };
        var maskedBig = new PropertyMetadata(4, "MaskedBlob", typeof(byte[]), false) { AuditTreatment = SpoAuditTreatment.Mask };
        Assert.Equal(SpoAuditTreatment.Mask, AuditResolution.ResolveTreatment(masked));
        Assert.Equal(SpoAuditTreatment.Mask, AuditResolution.ResolveTreatment(maskedBig));

        // Personal ([SpoGdpr]) and Confidential ([SpoPrivacy])
        var gdpr = new PropertyMetadata(5, "Ssn", typeof(string), false) { Protection = new ProtectionMetadata(isPersonalData: true) };
        var privacy = new PropertyMetadata(6, "Margin", typeof(decimal), false) { Protection = new ProtectionMetadata(isPersonalData: false) };
        Assert.Equal(SpoAuditTreatment.Personal, AuditResolution.ResolveTreatment(gdpr));
        Assert.Equal(SpoAuditTreatment.Confidential, AuditResolution.ResolveTreatment(privacy));

        // Personal/Confidential beats Mask
        var gdprMasked = new PropertyMetadata(7, "Ssn", typeof(string), false) { Protection = new ProtectionMetadata(isPersonalData: true), AuditTreatment = SpoAuditTreatment.Mask };
        var privacyMasked = new PropertyMetadata(8, "Margin", typeof(decimal), false) { Protection = new ProtectionMetadata(isPersonalData: false), AuditTreatment = SpoAuditTreatment.Mask };
        Assert.Equal(SpoAuditTreatment.Personal, AuditResolution.ResolveTreatment(gdprMasked));
        Assert.Equal(SpoAuditTreatment.Confidential, AuditResolution.ResolveTreatment(privacyMasked));

        // Big + Personal/Confidential -> SizeOnly
        var bigGdpr = new PropertyMetadata(9, "Photo", typeof(byte[]), false) { Protection = new ProtectionMetadata(isPersonalData: true) };
        var bigPrivacy = new PropertyMetadata(10, "Doc", typeof(byte[]), false) { Protection = new ProtectionMetadata(isPersonalData: false) };
        Assert.Equal(SpoAuditTreatment.SizeOnly, AuditResolution.ResolveTreatment(bigGdpr));
        Assert.Equal(SpoAuditTreatment.SizeOnly, AuditResolution.ResolveTreatment(bigPrivacy));

        // Exclude beats everything (Plain, Big, Mask, Personal, Confidential, Big+Personal)
        var excludedPlain = new PropertyMetadata(11, "A", typeof(string), false) { AuditTreatment = SpoAuditTreatment.Exclude };
        var excludedGdpr = new PropertyMetadata(12, "B", typeof(string), false) { Protection = new ProtectionMetadata(isPersonalData: true), AuditTreatment = SpoAuditTreatment.Exclude };
        var excludedBigGdpr = new PropertyMetadata(13, "C", typeof(byte[]), false) { Protection = new ProtectionMetadata(isPersonalData: true), AuditTreatment = SpoAuditTreatment.Exclude };
        Assert.Equal(SpoAuditTreatment.Exclude, AuditResolution.ResolveTreatment(excludedPlain));
        Assert.Equal(SpoAuditTreatment.Exclude, AuditResolution.ResolveTreatment(excludedGdpr));
        Assert.Equal(SpoAuditTreatment.Exclude, AuditResolution.ResolveTreatment(excludedBigGdpr));
    }

    [Fact]
    public void GeneratedMetadataCarriesAuditAttributesAndDefaults()
    {
        Assert.Null(AuditDefaultEntity.SpoMetadata.AuditLevel);
        Assert.Equal(SpoAuditLevel.Reads, AuditUpEntity.SpoMetadata.AuditLevel);
        Assert.Equal(SpoAuditLevel.Basic, AuditDownEntity.SpoMetadata.AuditLevel);

        var props = AuditDefaultEntity.SpoMetadata.Properties.ToDictionary(p => p.ClrName);
        Assert.Equal(SpoAuditTreatment.Plain, AuditResolution.ResolveTreatment(props["Name"]));
        Assert.Equal(SpoAuditTreatment.Mask, AuditResolution.ResolveTreatment(props["Card"]));
        Assert.Equal(SpoAuditTreatment.Exclude, AuditResolution.ResolveTreatment(props["Token"]));
        Assert.Equal(SpoAuditTreatment.Hash, AuditResolution.ResolveTreatment(props["Payload"]));
        Assert.Equal(SpoAuditTreatment.Mask, AuditResolution.ResolveTreatment(props["MaskedBlob"]));
    }

    [Fact]
    public void SealLagShorterThanOrEqualToLockWaitFailsActivationWithSpo1380()
    {
        var provider = new StubProvider();

        // SealLag == LockWait (10s) -> SPO1380
        var equal = Assert.Throws<SpoModelException>(() => new SpoModelBuilder()
            .AddModule<AuditUnitModule>()
            .UseLockWait(TimeSpan.FromSeconds(10))
            .UseAudit(SpoAuditLevel.Changes, a => a.SealLag(TimeSpan.FromSeconds(10)))
            .Build(provider));
        Assert.Equal(SpoModelException.AuditSealLagTooShort, equal.Code);

        // SealLag < LockWait -> SPO1380
        var shorter = Assert.Throws<SpoModelException>(() => new SpoModelBuilder()
            .AddModule<AuditUnitModule>()
            .UseLockWait(TimeSpan.FromSeconds(15))
            .UseAudit(SpoAuditLevel.Values, a => a.SealLag(TimeSpan.FromSeconds(5)))
            .Build(provider));
        Assert.Equal(SpoModelException.AuditSealLagTooShort, shorter.Code);

        // SealLag > LockWait -> succeeds
        var model = new SpoModelBuilder()
            .AddModule<AuditUnitModule>()
            .UseLockWait(TimeSpan.FromSeconds(10))
            .UseAudit(SpoAuditLevel.Values, a => a.SealLag(TimeSpan.FromSeconds(11)).ReadAuditFailure(SpoAuditFailure.Log).ReadKeyCap(500).CaptureClientInfo(true).NoSeals())
            .Build(provider);
        Assert.Equal(SpoAuditLevel.Values, model.AuditLevel);
        Assert.Equal(SpoAuditFailure.Log, model.AuditOptions.FailureMode);
        Assert.Equal(500, model.AuditOptions.ReadKeyCapValue);
        Assert.Equal(TimeSpan.FromSeconds(11), model.AuditOptions.SealLagValue);
        Assert.True(model.AuditOptions.CapturesClientInfo);
    }

    private sealed class StubProvider : ISpoProvider
    {
        public string Name => "Stub";
        public IReadOnlySet<SpoCapability> Capabilities { get; } = new HashSet<SpoCapability>(Enum.GetValues<SpoCapability>());
        public int MaxIdentifierLength => 128;
        public int MaxParameters => 999;
        public ISpoConnection Open(string connectionString) => throw new NotSupportedException();
    }
}
