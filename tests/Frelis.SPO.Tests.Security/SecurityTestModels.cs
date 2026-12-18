using Frelis.SPO.Abstractions.Audit;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.Providers;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Security;

namespace Frelis.SPO.Tests.Security;

/// <summary>An application's user class: one more column on the table of the built-in user, through the application's own migration stream.</summary>
[SpoEntity("5c1d7e90-3a4b-4c25-8d6f-0e1a2b3c4d01"), SpoMapInheritance(SpoInheritance.ParentTable)]
public sealed partial class AppUser : SpoUser
{
    [SpoField(1000), SpoMaxLength(40)] public string? Department { get => field; set => SetPropertyValue(nameof(Department), ref field, value); }
}

/// <summary>A user subject for checking stored credential export policy.</summary>
[SpoEntity("913553e2-ca4f-4f20-a65e-f163af3e86b9"), SpoMapInheritance(SpoInheritance.ParentTable), SpoDataSubject]
public sealed partial class CredentialSubjectUser : SpoUser;

public sealed class CredentialSubjectUserModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [CredentialSubjectUser.SpoMetadata];
}

/// <summary>A user with application-level saving hooks, to verify the credential invariant at commit.</summary>
[SpoEntity("913553e2-ca4f-4f20-a65e-f163af3e86ba"), SpoMapInheritance(SpoInheritance.ParentTable)]
public sealed partial class CredentialInvariantUser : SpoUser
{
    internal string? CredentialForSaving { get; set; }
    internal bool InvalidServerCredential { get; set; }
    internal string? CredentialForServerSaving { get; set; }

    protected override void OnSaving(SpoSavingContext save)
    {
        base.OnSaving(save);
        if (CredentialForSaving is { } credential)
            PasswordHash = credential;
    }

    protected override void OnSavingServer(SpoSavingContext save)
    {
        base.OnSavingServer(save);
        if (InvalidServerCredential)
            PasswordHash = "invalid-fixture-credential";
        else if (CredentialForServerSaving is { } credential)
            PasswordHash = credential;
    }

    protected override async ValueTask OnSavingServerAsync(SpoSavingContext save)
    {
        await base.OnSavingServerAsync(save);
        if (InvalidServerCredential)
            PasswordHash = "invalid-fixture-credential";
        else if (CredentialForServerSaving is { } credential)
            PasswordHash = credential;
    }
}

public sealed class CredentialInvariantUserModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [CredentialInvariantUser.SpoMetadata];
}

[SpoValueType]
public readonly record struct SecuritySecretValue(
    [property: SpoField(1)] string First,
    [property: SpoField(2)] string Second,
    [property: SpoField(3)] string? Third);

/// <summary>An application user who is also a data subject.</summary>
[SpoEntity("9147acb3-7552-4c0c-8a35-3d3c987ee03d"), SpoMapInheritance(SpoInheritance.ParentTable), SpoDataSubject]
public sealed partial class ExportableUser : SpoUser
{
    [SpoField(1000), SpoExportExclude, SpoAuditExclude]
    public SecuritySecretValue? RecoverySecret { get => field; set => SetPropertyValue(nameof(RecoverySecret), ref field, value); }
}

public sealed class ExportableUserModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [ExportableUser.SpoMetadata];
}

/// <summary>A second user class, only to name twice.</summary>
[SpoEntity("5c1d7e90-3a4b-4c25-8d6f-0e1a2b3c4d02"), SpoMapInheritance(SpoInheritance.ParentTable)]
public sealed partial class OtherUser : SpoUser
{
    [SpoField(1000)] public int Level { get => field; set => SetPropertyValue(nameof(Level), ref field, value); }
}

/// <summary>The application's module that lists its user class.</summary>
public sealed class AppUserModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [AppUser.SpoMetadata];
}

/// <summary>A derived user class that overrides the security hooks without calling base, to test fail-closed enforcement in SecurityWriteGate (P1.F14.4 carry-over).</summary>
[SpoEntity("5c1d7e90-3a4b-4c25-8d6f-0e1a2b3c4d14"), SpoMapInheritance(SpoInheritance.ParentTable)]
public sealed partial class BypassUser : SpoUser
{
    [SpoField(1000), SpoMaxLength(40)] public string? Note { get => field; set => SetPropertyValue(nameof(Note), ref field, value); }

    protected override void OnSavingServer(SpoSavingContext context)
    {
        // Deliberately omits base.OnSavingServer(context).
    }

    protected override ValueTask OnSavingServerAsync(SpoSavingContext context) => ValueTask.CompletedTask;

    protected override void OnDeleting(SpoDeletingContext context)
    {
        // Deliberately omits base.OnDeleting(context).
    }

    protected override ValueTask OnDeletingAsync(SpoDeletingContext context) => ValueTask.CompletedTask;
}

/// <summary>The module carrying <see cref="BypassUser"/>.</summary>
public sealed class BypassUserModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [BypassUser.SpoMetadata];
}

/// <summary>One plain class of an application, to show that a model without security keeps its tables.</summary>
[SpoEntity("5c1d7e90-3a4b-4c25-8d6f-0e1a2b3c4d03")]
public sealed partial class SecPlainNote : Frelis.SPO.Abstractions.Entities.SPOLiteObject<Guid>
{
    [SpoField(1), SpoMaxLength(40)] public string Text { get => field; set => SetPropertyValue(nameof(Text), ref field, value); } = "";
}

public sealed class SecPlainModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [SecPlainNote.SpoMetadata];
}

/// <summary>An application class with the full base: its table gets the Guid id columns next to the "by" columns with built-in security (card P1.F14.2).</summary>
[SpoEntity("5c1d7e90-3a4b-4c25-8d6f-0e1a2b3c4d04")]
public sealed partial class SecNote : SPOBaseObject
{
    [SpoField(1), SpoMaxLength(40)] public string Title { get => field; set => SetPropertyValue(nameof(Title), ref field, value); } = "";
}

public sealed class SecNoteModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [SecNote.SpoMetadata];
}

/// <summary>A root class for the rule tests (card P1.F14.4): a rule on it applies to the classes below it.</summary>
[SpoEntity("5c1d7e90-3a4b-4c25-8d6f-0e1a2b3c4d05")]
public partial class RuleAsset : SPOBaseObject
{
    [SpoField(1), SpoMaxLength(40)] public string Name { get => GetPropertyValue(nameof(Name), ref field); set => SetPropertyValue(nameof(Name), ref field, value); } = "";
}

/// <summary>A class below <see cref="RuleAsset"/>.</summary>
[SpoEntity("5c1d7e90-3a4b-4c25-8d6f-0e1a2b3c4d06"), SpoMapInheritance(SpoInheritance.ParentTable)]
public partial class RuleVehicle : RuleAsset
{
    [SpoField(3)] public int Wheels { get => field; set => SetPropertyValue(nameof(Wheels), ref field, value); }
}

/// <summary>A class with a field that rules protect.</summary>
[SpoEntity("5c1d7e90-3a4b-4c25-8d6f-0e1a2b3c4d07")]
public sealed partial class RuleEmployee : SPOBaseObject
{
    [SpoField(1), SpoMaxLength(40)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";

    [SpoField(2)] public int Salary { get => GetPropertyValue(nameof(Salary), ref field); set => SetPropertyValue(nameof(Salary), ref field, value); }
}

/// <summary>The module of the rule tests.</summary>
public sealed class RuleModelModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [RuleAsset.SpoMetadata, RuleVehicle.SpoMetadata, RuleEmployee.SpoMetadata];
}

/// <summary>A company-owned document for the query filter tests (card P1.F14.6): a protected field, a reference and a collection of classes a role may not read.</summary>
[SpoCompanyOwned]
[SpoEntity("5c1d7e90-3a4b-4c25-8d6f-0e1a2b3c4d10")]
public sealed partial class QfDoc : SPOBaseObject
{
    [SpoField(1), SpoMaxLength(60)] public string Title { get => field; set => SetPropertyValue(nameof(Title), ref field, value); } = "";

    [SpoField(2)] public int Amount { get => field; set => SetPropertyValue(nameof(Amount), ref field, value); }

    [SpoField(3)] public int Secret { get => GetPropertyValue(nameof(Secret), ref field); set => SetPropertyValue(nameof(Secret), ref field, value); }

    [SpoField(4), SpoAssociation("QfDoc-Hidden")] public partial QfHidden? Hidden { get; set; }

    [SpoAssociation("QfLine-Doc")] public partial SpoCollection<QfLine> Lines { get; }
}

/// <summary>A company-owned class no test role grants: a reference to it loads nothing.</summary>
[SpoCompanyOwned]
[SpoEntity("5c1d7e90-3a4b-4c25-8d6f-0e1a2b3c4d11")]
public sealed partial class QfHidden : SPOBaseObject
{
    [SpoField(1), SpoMaxLength(40)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";

    [SpoAssociation("QfDoc-Hidden")] public partial SpoCollection<QfDoc> Docs { get; }
}

/// <summary>A company-owned line of a <see cref="QfDoc"/> no test role grants: the collection loads empty.</summary>
[SpoCompanyOwned]
[SpoEntity("5c1d7e90-3a4b-4c25-8d6f-0e1a2b3c4d12")]
public sealed partial class QfLine : SPOBaseObject
{
    [SpoField(1), SpoMaxLength(40)] public string Text { get => field; set => SetPropertyValue(nameof(Text), ref field, value); } = "";

    [SpoField(2), SpoAssociation("QfLine-Doc")] public partial QfDoc? Doc { get; set; }
}

/// <summary>A class that is not company-owned: the set of the context's current company filters it.</summary>
[SpoEntity("5c1d7e90-3a4b-4c25-8d6f-0e1a2b3c4d13")]
public sealed partial class QfShared : SPOBaseObject
{
    [SpoField(1), SpoMaxLength(60)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";

    [SpoField(2)] public int Level { get => field; set => SetPropertyValue(nameof(Level), ref field, value); }
}

/// <summary>The module of the query filter tests.</summary>
public sealed class QueryFilterModelModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [QfDoc.SpoMetadata, QfHidden.SpoMetadata, QfLine.SpoMetadata, QfShared.SpoMetadata];
}

/// <summary>The two security shapes of card P1.F14.1.</summary>
public enum SecurityCase
{
    /// <summary><c>UseSecurity(o =&gt; o.ExternalIdentity())</c>: the rule tables only.</summary>
    External,

    /// <summary><c>UseSecurity(o =&gt; { })</c>: the rule tables and the user, user-company and user-role tables.</summary>
    BuiltIn,
}

/// <summary>The security models the suites and the golden schema tests of the providers share.</summary>
public static class SecuritySchemaCases
{
    /// <summary>The tables of the rule part, in both modes.</summary>
    public static readonly string[] RuleTables =
    [
        "spo_role", "spo_role_implies", "spo_access_rule", "spo_protected_field", "spo_member_grant", "spo_operation_grant",
        "spo_security_settings", "spo_security_version",
    ];

    /// <summary>The built-in user and external-login tables.</summary>
    public static readonly string[] UserTables = ["spo_user", "spo_user_company", "spo_user_role", "spo_user_login", "spo_user_state", "spo_security_challenge", "spo_login_state", "spo_recovery_code", "spo_passkey"];

    /// <summary>The tables that come with the sign-in cards after <c>0.1.0-alpha.5</c> and must not exist yet.</summary>
    public static readonly string[] SignInTables = ["spo_user_state", "spo_security_challenge", "spo_login_state", "spo_recovery_code", "spo_passkey"];

    /// <summary>A model builder with security in the given shape and, when asked, tenant and company mode and more security options.</summary>
    public static SpoModelBuilder Builder(SecurityCase shape, bool tenantMode = false, bool companyMode = false, Action<SpoSecurityOptions>? configure = null)
    {
        var builder = new SpoModelBuilder().UseSecurity(o =>
        {
            if (shape == SecurityCase.External)
                o.ExternalIdentity();
            configure?.Invoke(o);
        });
        if (tenantMode)
            builder.UseTenantMode();
        if (companyMode)
            builder.UseCompanyMode();
        return builder;
    }

    /// <summary>The golden file of the DDL of the tables of a shape.</summary>
    public static string GoldenName(SecurityCase shape) => shape == SecurityCase.External ? "security-schema-external" : "security-schema-builtin";

    /// <summary>The tables a provider makes of a shape, in model order; the golden schema tests render them with the provider's dialect.</summary>
    public static IReadOnlyList<SchemaTable> Tables(ISpoProvider provider, SecurityCase shape) => Builder(shape).Build(provider).Schema.Tables;
}
