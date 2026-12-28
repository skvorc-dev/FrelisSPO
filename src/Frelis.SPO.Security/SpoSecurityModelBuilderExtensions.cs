using System.Runtime.CompilerServices;
using Frelis.SPO.Core.Model;

namespace Frelis.SPO.Security;

/// <summary>Switches security on for a model (D-89, D-149, card P1.F14.1).</summary>
public static class SpoSecurityModelBuilderExtensions
{
    private static readonly ConditionalWeakTable<SpoModelBuilder, SpoSecurityOptions> Configured = new();

    /// <summary>Adds the security tables to the model: the roles and rule tables always, the user tables unless the identity is external.</summary>
    /// <param name="builder">The model builder.</param>
    /// <param name="configure">Sets the options; <c>o =&gt; o.ExternalIdentity()</c> keeps the rules and drops the built-in users.</param>
    /// <returns>The builder, for chaining.</returns>
    /// <remarks>
    /// <para>Experimental (D-64). The tables belong to the migration stream <c>spo.security</c> and are created with the model like the
    /// tables of any module: <c>CreateOrCheck</c> creates them, and the application's scaffolded migrations carry them. Without
    /// this call a model has no security table, no column and no cost (D-72).</para>
    /// <para>With security on, an ObjectSpace takes only a context the model's security service sealed (<see cref="SpoSecurity.Create"/>,
    /// D-177): <c>SpoExecutionContext.Create</c>, another model's context and no context are refused with SPO1295, before any database call. The
    /// system ObjectSpace is unchanged. With built-in users every full base class also gets a <see cref="Guid"/> id column next to each "by" column
    /// (<c>CreatedById</c>, <c>ModifiedById</c>, <c>DeletedById</c>), added by an additive migration; with an external identity there is none.
    /// Not yet: a remote client (the middle tier) builds its own context and is refused until card P1.F14.15.</para>
    /// <para>The tables are tenant-isolated in tenant mode. Without tenant mode the settings and the version have one row, with the key
    /// <see cref="Guid.Empty"/>; without company mode every company value in them is the empty key.</para>
    /// <para>It throws <see cref="SpoSecurityException"/> for options that cannot go together, and when called twice on one builder.
    /// What the tables mean, who may change them and how sign-in works come with the cards after this one.</para>
    /// </remarks>
    /// <exception cref="SpoSecurityException">The options are not valid, or the builder already has security.</exception>
    public static SpoModelBuilder UseSecurity(this SpoModelBuilder builder, Action<SpoSecurityOptions> configure) =>
        Configure(builder, null, configure);

    /// <summary>Adds built-in security tables and the code-level password policy for this model.</summary>
    /// <param name="builder">The model builder.</param>
    /// <param name="policy">The minimum password policy enforced for every tenant.</param>
    /// <param name="configure">The model's built-in security options.</param>
    /// <returns>The builder, for chaining.</returns>
    public static SpoModelBuilder UseSecurity(this SpoModelBuilder builder, SpoPasswordPolicy policy, Action<SpoSecurityOptions> configure)
    {
        ArgumentNullException.ThrowIfNull(policy);
        return Configure(builder, policy, configure);
    }

    private static SpoModelBuilder Configure(SpoModelBuilder builder, SpoPasswordPolicy? policy, Action<SpoSecurityOptions> configure)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(configure);
        if (Configured.TryGetValue(builder, out _))
            throw SpoSecurityException.Twice();
        var options = new SpoSecurityOptions();
        configure(options);
        options.Validate(policy);
        Configured.Add(builder, options);
        // D-177: every context an ObjectSpace of this model takes is sealed by the model's security service, so the model asks the realm.
        var realm = new SecurityRealm(options.IsExternal, options.CodeRoles, options.CodeProtectedFields, options.RefreshInterval, options.CacheSize, policy, options.PasswordHashSettings, options.PasswordLoginMode,
            options.MfaRequirement, options.ExternalMfaMode, options.PasskeySettings, options.RemovePasswordAfterPasskey,
            options.ContextItemsCallback);
        builder.UseContextAdmission(realm);
        // D-89, card P1.F14.5: a change of security data made through this instance drops the cached permissions at once (the realm is the sink).
        builder.UseSecurityChangeSink(realm);
        // D-89, card P1.F14.4: bulk changes skip the hooks that decide who may change security data, so the package's own gate refuses them.
        builder.UseWriteGate(new SecurityDataGate());
        // D-89, card P1.F14.7: per-row-company write gate with structured denial explanations (also catches derived user hook bypasses).
        builder.UseWriteGate(new SecurityWriteGate(realm));
        // D-88, card P1.F14.6: the rows (by company groups) and the protected fields the compiled permission sets grant, as SQL through the one filter pipeline.
        builder.UseQueryFilter(new SecurityQueryFilter(realm));
        builder.UseFieldAccess(new SecurityFieldAccess(realm));
        // D-88, D-177: built-in users get the Guid id columns next to the "by" columns; an external identity has none, its text columns hold the user id.
        if (!options.IsExternal)
            builder.UseActorIds();
        return options.IsExternal ? builder.AddModule<SecurityExternalModule>() : builder.AddModule<SecurityBuiltInModule>();
    }
}
