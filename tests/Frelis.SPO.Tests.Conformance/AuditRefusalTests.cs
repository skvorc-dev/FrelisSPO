using System.Globalization;
using Frelis.SPO.Abstractions.Audit;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Core.Audit;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

/// <summary>What the tests of refused writes share: a class of audit level <c>Security</c>, a refused field and the count of <c>Denied</c> entries (D-92).</summary>
public abstract class AuditRefusalTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    protected const string Refused = "refused-value-7c41";

    protected sealed class DenyProtectedText : ISpoFieldAccess
    {
        public SpoFieldGrant Grant(EntityMetadata type, PropertyMetadata field, SpoOperation operation, ISpoExecutionContext context) =>
            operation != SpoOperation.Read && field.ClrName == nameof(AuditSecureRecord.ProtectedText) ? SpoFieldGrant.Denied : SpoFieldGrant.Granted;
    }

    protected ISpoObjectSpaceFactory Factory(Action<SpoDataLayerOptions> configure) => Db.CreateFactory(
        new SpoModelBuilder().AddModule<AuditSecurityModule>().UseAudit(SpoAuditLevel.Basic, a => a.NoSeals()).Define(), configure);

    private long Entries(string condition) => Convert.ToInt64(
        Db.Scalar($"SELECT COUNT(*) FROM \"{AuditTables.AuditName}\" WHERE {condition}"), CultureInfo.InvariantCulture);

    protected void AssertDenied(int count, string reason)
    {
        Assert.Equal(count, Entries($"\"kind\" = {(int)SpoAuditKind.Denied}"));
        Assert.Equal(count, Entries($"\"kind\" = {(int)SpoAuditKind.Denied} AND \"reason\" = '{reason}' AND \"entity_name\" LIKE '%{nameof(AuditSecureRecord)}'"));
        Assert.Equal(0, Entries($"\"reason\" LIKE '%{Refused}%'"));
    }
}
