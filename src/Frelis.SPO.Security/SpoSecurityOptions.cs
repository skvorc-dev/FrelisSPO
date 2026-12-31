using System.Linq.Expressions;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Security.Resources;
using Frelis.SPO.Security.Passwords;

namespace Frelis.SPO.Security;

/// <summary>The options of <c>UseSecurity</c>: how users are known to the model and what the security tables hold (D-89, D-149, card P1.F14.1).</summary>
/// <remarks>
/// <para>Experimental (D-64). Without a call to <see cref="ExternalIdentity"/> everything is built in: users, their companies and role
/// assignments are rows of the model. With it the application supplies who the user is and which roles the user holds, and the model
/// has the role and rule tables only.</para>
/// <para>The password policy overload of <c>UseSecurity</c> configures password hashing for built-in users.</para>
/// </remarks>
public sealed class SpoSecurityOptions
{
    private const int MaxRoleNameLength = 250;

    private readonly SpoSecurityRolesBuilder roles = new();
    private readonly List<CodeProtectedField> protectedFields = [];
    private Type? userType;

    internal Action<SpoSecurityContext, SpoSecurityContextItems>? ContextItemsCallback { get; private set; }

    /// <summary>Sets the host callback that supplies application items when a local context is issued.</summary>
    /// <param name="configure">A synchronous callback invoked once after the identity and initial company selection are validated.</param>
    /// <returns>These options, for chaining.</returns>
    /// <remarks>
    /// Experimental. The callback sees the validated scope and adds immutable items with <see cref="SpoSecurityContextItems.SetItem{T}"/>.
    /// A middle-tier request uses its own context item hook. Narrowing a context drops its application items.
    /// Calling this method again replaces the earlier callback.
    /// </remarks>
    public SpoSecurityOptions ContextItems(Action<SpoSecurityContext, SpoSecurityContextItems> configure)
    {
        ArgumentNullException.ThrowIfNull(configure);
        ContextItemsCallback = configure;
        return this;
    }

    internal SpoSecurityOptions()
    {
    }

    /// <summary>Whether <see cref="ExternalIdentity"/> was called.</summary>
    internal bool IsExternal { get; private set; }

    /// <summary>The application's user class, or null for <see cref="SpoUser"/> itself.</summary>
    internal Type? UserClass => userType;

    /// <summary>The roles defined in code, checked by <see cref="Validate"/>.</summary>
    internal IReadOnlyList<CodeRole> CodeRoles { get; private set; } = [];

    /// <summary>The fields the code protects, seeded into every tenant by <see cref="ISpoSecurity.SeedRolesAsync"/>.</summary>
    internal IReadOnlyList<CodeProtectedField> CodeProtectedFields => protectedFields;

    /// <summary>Keeps the rules, roles, protected fields and operations but takes the user and the role names from the application's own sign-in (D-149).</summary>
    /// <returns>These options, for chaining.</returns>
    /// <remarks>
    /// The model gets no table of users, assignments or sign-in. It is an error to combine it with an option that only built-in users have
    /// (<see cref="SpoSecurityException.ExternalIdentityWithBuiltInOption"/>), whatever the order of the calls.
    /// </remarks>
    public SpoSecurityOptions ExternalIdentity()
    {
        IsExternal = true;
        return this;
    }

    /// <summary>Names the application's own user class, derived from <see cref="SpoUser"/>, which adds its columns through the application's migration stream.</summary>
    /// <typeparam name="TUser">The class; it is listed in one of the application's modules, as every entity class is.</typeparam>
    /// <returns>These options, for chaining.</returns>
    /// <remarks>
    /// <para>Built-in users only: together with <see cref="ExternalIdentity"/> it is an error (<see cref="SpoSecurityException.ExternalIdentityWithBuiltInOption"/>).
    /// Naming two different classes is an error too (<see cref="SpoSecurityException.UserTypeConflict"/>).</para>
    /// <para>It does not register the class: the module of the application does, and the model's own checks of references and hierarchies
    /// apply to it there.</para>
    /// </remarks>
    public SpoSecurityOptions UserType<TUser>() where TUser : SpoUser
    {
        if (userType is not null && userType != typeof(TUser))
            throw SpoSecurityException.TwoUserTypes(userType.Name, typeof(TUser).Name);
        userType = typeof(TUser);
        return this;
    }

    /// <summary>Checks the options as a whole; the order of the calls does not matter.</summary>
    /// <summary>Defines roles in code; they are seeded into every tenant and code wins over data (card P1.F14.3).</summary>
    /// <param name="configure">Adds the roles to the builder. It runs now; the roles are checked when <c>UseSecurity</c> returns.</param>
    /// <returns>These options, to chain.</returns>
    /// <remarks>
    /// May be called more than once. Works in both modes: with <see cref="ExternalIdentity"/> the role names of the application's own sign-in are matched to
    /// these roles and to the roles of the tenant's data. Seeding is <see cref="ISpoSecurity.SeedRolesAsync"/>.
    /// </remarks>
    /// <exception cref="ArgumentNullException"><paramref name="configure"/> is null.</exception>
    public SpoSecurityOptions Roles(Action<SpoSecurityRolesBuilder> configure)
    {
        ArgumentNullException.ThrowIfNull(configure);
        configure(roles);
        return this;
    }

    /// <summary>Protects a field: a type grant alone no longer covers it, a role needs a member grant for it (card P1.F14.4).</summary>
    /// <typeparam name="T">The entity class that declares the field, or a class below it.</typeparam>
    /// <param name="field">The field, as <c>e =&gt; e.Salary</c>.</param>
    /// <returns>These options, to chain.</returns>
    /// <remarks>
    /// Seeded into every tenant as a row of <c>spo_protected_field</c> (<see cref="ISpoSecurity.SeedRolesAsync"/>). The seeder only adds: removing the call does
    /// not unprotect the field in tenants that have the row, because dropping a protection is never done by accident; delete the row to unprotect it.
    /// Whether the class and field belong to the model is checked when <see cref="SpoSecurity.Create"/> reads the definition.
    /// </remarks>
    /// <exception cref="ArgumentNullException"><paramref name="field"/> is null.</exception>
    /// <exception cref="ArgumentException"><paramref name="field"/> is not a plain property of the class.</exception>
    public SpoSecurityOptions ProtectField<T>(Expression<Func<T, object?>> field)
        where T : SPOLiteObject
    {
        var protectedField = new CodeProtectedField(typeof(T), FieldSelector.NameOf(field));
        if (!protectedFields.Contains(protectedField))
            protectedFields.Add(protectedField);
        return this;
    }

    /// <summary>The default of <see cref="SecurityRefreshInterval"/>.</summary>
    internal static readonly TimeSpan DefaultRefreshInterval = TimeSpan.FromSeconds(2);

    /// <summary>The default of <see cref="PermissionCacheSize"/>.</summary>
    internal const int DefaultCacheSize = 4096;

    /// <summary>How long an instance trusts what it read of a tenant's security version and a user's stamp before an ObjectSpace's first database call reads them again.</summary>
    internal TimeSpan RefreshInterval { get; private set; } = DefaultRefreshInterval;

    /// <summary>The most compiled permission sets one instance keeps.</summary>
    internal int CacheSize { get; private set; } = DefaultCacheSize;

    /// <summary>Sets how long what an instance knows of the security version and of a user's stamp is trusted (default 2 seconds, card P1.F14.5).</summary>
    /// <param name="interval">At least zero and at most 1 hour; zero reads at every ObjectSpace's first database call.</param>
    /// <returns>These options, to chain.</returns>
    /// <remarks>
    /// A change made through this instance is seen at once; a change made by another instance reaches the reads of an ObjectSpace within this interval, and a
    /// commit always checks the stored version itself, so a write never uses a rule older than the commit's own transaction sees. A longer interval saves one
    /// small read per interval and tenant; it never lets a write through on a revoked right. Experimental (D-64).
    /// </remarks>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="interval"/> is negative or over an hour.</exception>
    public SpoSecurityOptions SecurityRefreshInterval(TimeSpan interval)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(interval, TimeSpan.Zero);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(interval, TimeSpan.FromHours(1));
        RefreshInterval = interval;
        return this;
    }

    /// <summary>Sets the separate bounds for compiled permission sets and built-in user observations (default 4,096 each, card P1.F14.5).</summary>
    /// <param name="entries">At least 1.</param>
    /// <returns>These options, to chain.</returns>
    /// <remarks>Each cache gives recently used entries a second chance during eviction. Experimental (D-64).</remarks>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="entries"/> is below 1.</exception>
    public SpoSecurityOptions PermissionCacheSize(int entries)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(entries, 1);
        CacheSize = entries;
        return this;
    }

    internal PasskeyOptions? PasskeySettings { get; private set; }
    internal bool RemovePasswordAfterPasskey { get; private set; }

    /// <summary>Enables passkeys for the relying party and its exact HTTPS origins.</summary>
    /// <param name="relyingPartyId">The DNS name of the WebAuthn relying party.</param>
    /// <param name="origins">The HTTPS origins allowed to complete WebAuthn ceremonies.</param>
    /// <returns>These options, for chaining.</returns>
    public SpoSecurityOptions Passkeys(string relyingPartyId, params string[] origins)
    {
        PasskeySettings = PasskeyOptions.Parse(relyingPartyId, origins);
        return this;
    }

    /// <summary>Removes the stored password after that user successfully registers a passkey.</summary>
    /// <returns>These options, for chaining.</returns>
    public SpoSecurityOptions RemovePasswordOnPasskey()
    {
        RemovePasswordAfterPasskey = true;
        return this;
    }

    internal SpoMfaRequirement? MfaRequirement { get; private set; }
    internal SpoExternalLoginMfa? ExternalMfaMode { get; private set; }

    /// <summary>Sets the model's minimum authenticator requirement. A tenant can apply a stronger rule.</summary>
    /// <param name="requirement">The minimum MFA requirement for the model.</param>
    public SpoSecurityOptions RequireMfa(SpoMfaRequirement requirement)
    {
        if (!Enum.IsDefined(requirement))
            throw SpoSecurityException.MfaConfiguration();
        MfaRequirement = requirement;
        return this;
    }

    /// <summary>Controls whether tenant settings can trust a host-verified external login to satisfy MFA.</summary>
    /// <param name="mode">Whether tenant settings may trust a host-verified external sign-in to satisfy MFA.</param>
    public SpoSecurityOptions ExternalLoginMfa(SpoExternalLoginMfa mode)
    {
        if (!Enum.IsDefined(mode))
            throw SpoSecurityException.MfaConfiguration();
        ExternalMfaMode = mode;
        return this;
    }

    internal SpoPasswordLogin? PasswordLoginMode { get; private set; }

    /// <summary>Controls whether built-in users can use passwords alongside other primary factors.</summary>
    /// <param name="mode">The mode. The password policy overload defaults to <see cref="SpoPasswordLogin.Enabled"/>.</param>
    /// <returns>These options, for chaining.</returns>
    public SpoSecurityOptions PasswordLogin(SpoPasswordLogin mode)
    {
        if (!Enum.IsDefined(mode))
            throw SpoSecurityException.PasswordConfiguration();
        PasswordLoginMode = mode;
        return this;
    }

    internal PasswordHashSettings PasswordHashSettings { get; private set; } = PasswordHashSettings.Default;
    private bool passwordHashingConfigured;

    /// <summary>Sets Argon2id costs, accepted stored-hash ceilings, and the number of hash operations that can run concurrently.</summary>
    /// <remarks>The defaults are 64 MiB with three passes, stored-hash ceilings of 256 MiB and ten passes, and one concurrent slot per processor.
    /// Memory consumption scales with the number of active operations and the cost of each hash that is verified.</remarks>
    /// <param name="memoryKiB">The memory cost in KiB for new password hashes. Replacing a stored hash keeps its higher cost, up to <paramref name="maximumMemoryKiB"/>.</param>
    /// <param name="passes">The number of passes for new password hashes. Replacing a stored hash keeps its higher count, up to <paramref name="maximumPasses"/>.</param>
    /// <param name="maximumMemoryKiB">The highest memory cost in KiB accepted when verifying a stored password hash.</param>
    /// <param name="maximumPasses">The highest pass count accepted when verifying a stored password hash.</param>
    /// <param name="maxConcurrentPasswordHashes">The maximum number of password hash operations that can run concurrently, or null for one slot per processor.</param>
    public SpoSecurityOptions PasswordHashing(int memoryKiB = 65_536, int passes = 3, int maximumMemoryKiB = 262_144,
        int maximumPasses = 10, int? maxConcurrentPasswordHashes = null)
    {
        PasswordHashSettings = new(memoryKiB, passes, maximumMemoryKiB, maximumPasses,
            maxConcurrentPasswordHashes ?? Environment.ProcessorCount);
        passwordHashingConfigured = true;
        return this;
    }

    internal void Validate(SpoPasswordPolicy? passwordPolicy)
    {
        if (IsExternal && userType is not null)
            throw SpoSecurityException.ExternalWithBuiltIn("UserType<" + userType.Name + ">()");
        if (IsExternal && passwordHashingConfigured)
            throw SpoSecurityException.ExternalWithBuiltIn(nameof(PasswordHashing));
        if (IsExternal && passwordPolicy is not null)
            throw SpoSecurityException.ExternalWithBuiltIn("UseSecurity(SpoPasswordPolicy, ...)");
        if (IsExternal && PasskeySettings is not null)
            throw SpoSecurityException.ExternalWithBuiltIn(nameof(Passkeys));
        if (IsExternal && RemovePasswordAfterPasskey)
            throw SpoSecurityException.ExternalWithBuiltIn(nameof(RemovePasswordOnPasskey));
        if (RemovePasswordAfterPasskey && PasskeySettings is null)
            throw SpoSecurityException.PasskeyConfiguration();
        if (IsExternal && MfaRequirement is not null)
            throw SpoSecurityException.ExternalWithBuiltIn(nameof(RequireMfa));
        if (IsExternal && ExternalMfaMode is not null)
            throw SpoSecurityException.ExternalWithBuiltIn(nameof(ExternalLoginMfa));
        if (IsExternal && PasswordLoginMode is not null)
            throw SpoSecurityException.ExternalWithBuiltIn(nameof(PasswordLogin));
        if (((passwordHashingConfigured || PasswordLoginMode is SpoPasswordLogin.Enabled or SpoPasswordLogin.DisabledWhenExternalLinked)
                && passwordPolicy is null) || !PasswordHashSettings.IsValid)
            throw SpoSecurityException.PasswordConfiguration();
        CodeRoles = CheckRoles();
    }

    private List<CodeRole> CheckRoles()
    {
        var byName = new Dictionary<string, SpoRoleDefinition>(StringComparer.Ordinal);
        var byCase = new HashSet<string>(StringComparer.Ordinal);
        foreach (var role in roles.Roles)
        {
            if (string.IsNullOrWhiteSpace(role.Name) || role.Name.Length > MaxRoleNameLength)
                throw SpoSecurityException.InvalidRoleDefinition(SecurityMessages.RoleNameInvalid);
            if (!byName.TryAdd(role.Name, role) || !byCase.Add(RoleRules.CaseForm(role.Name)))
                throw SpoSecurityException.InvalidRoleDefinition(SecurityMessages.RoleNameRepeated(role.Name));
        }
        foreach (var role in byName.Values)
            CheckGrants(role);
        foreach (var role in byName.Values)
            foreach (var other in role.ImpliedNames)
            {
                if (!byName.ContainsKey(other))
                    throw SpoSecurityException.InvalidRoleDefinition(SecurityMessages.RoleImpliesUnknown(role.Name, other));
                if (string.Equals(other, role.Name, StringComparison.Ordinal))
                    throw SpoSecurityException.InvalidRoleDefinition(SecurityMessages.RoleImpliesCycle(role.Name));
            }
        // A cycle among the roles of the code: walk from each role and see whether it comes back.
        foreach (var role in byName.Values)
            if (Reaches(byName, role.ImpliedNames, role.Name))
                throw SpoSecurityException.InvalidRoleDefinition(SecurityMessages.RoleImpliesCycle(role.Name));
        return [.. byName.Values.Select(r => new CodeRole(r.Name, r.IsAdministrative, [.. r.ImpliedNames.Distinct(StringComparer.Ordinal)], Distinct(r.Rules), Distinct(r.Fields),
            [.. r.NamedOperations.Distinct(StringComparer.Ordinal)]))];
    }

    private static List<T> Distinct<T>(IEnumerable<T> items) => [.. items.Distinct()];

    // What a role grants is checked as the roles are: a wrong set is a definition error at startup, not a rule that grants nothing at run time.
    private static void CheckGrants(SpoRoleDefinition role)
    {
        foreach (var rule in role.Rules)
            if (rule.Operations == SpoOperations.None || (rule.Operations & ~SpoOperations.All) != 0)
                throw SpoSecurityException.InvalidRoleDefinition(SecurityMessages.RuleOperationsInvalid(role.Name, rule.EntityType.Name));
        foreach (var field in role.Fields)
            if (field.Access == SpoOperations.None || (field.Access & ~(SpoOperations.Read | SpoOperations.Write)) != 0)
                throw SpoSecurityException.InvalidRoleDefinition(SecurityMessages.FieldAccessInvalid(role.Name, field.EntityType.Name, field.FieldName));
        foreach (var name in role.NamedOperations)
            if (!OperationNames.IsValid(name))
                throw SpoSecurityException.InvalidRoleDefinition(SecurityMessages.OperationNameInvalid(role.Name));
    }

    private static bool Reaches(Dictionary<string, SpoRoleDefinition> byName, IEnumerable<string> start, string target)
    {
        var visited = new HashSet<string>(StringComparer.Ordinal);
        var pending = new Stack<string>(start);
        while (pending.Count > 0)
        {
            var name = pending.Pop();
            if (string.Equals(name, target, StringComparison.Ordinal))
                return true;
            if (!visited.Add(name))
                continue;
            foreach (var next in byName[name].ImpliedNames)
                pending.Push(next);
        }
        return false;
    }
}
