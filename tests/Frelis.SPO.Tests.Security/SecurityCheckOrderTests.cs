using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Core.Diagnostics;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Security;
using Frelis.SPO.Tests.Conformance;
using Xunit;

namespace Frelis.SPO.Tests.Security;

/// <summary>
/// The right to change security data is asked before any check that reads or compares stored data: a caller without it gets
/// <see cref="SpoSecurityException.SecurityDataDenied"/> alone, with the same message and the same statements whether the stored fact is true or not; a
/// caller with the right still gets the specific code.
/// </summary>
public abstract class SecurityCheckOrderTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private readonly RecordingTrace trace = new();

    private sealed class Env(SpoModelDefinition definition, ISpoObjectSpaceFactory factory, ISpoSecurity security) : IDisposable
    {
        internal SpoModelDefinition Definition { get; } = definition;

        internal ISpoObjectSpaceFactory Factory { get; } = factory;

        internal ISpoSecurity Security { get; } = security;

        public void Dispose() => ((IDisposable)Factory).Dispose();
    }

    private sealed record Outcome(string[] Codes, string[] Messages, int Statements);

    private sealed record Case(string Code, Action<ISpoObjectSpace> True, Action<ISpoObjectSpace> False);

    private async Task<Env> MakeAsync(SecurityCase shape)
    {
        var definition = new SpoModelBuilder().UseSecurity(o =>
        {
            if (shape == SecurityCase.External)
                o.ExternalIdentity();
            o.Roles(r =>
            {
                r.Add("Test.Admin").Administrative();
                r.Add("Test.Manager").AllowOperation("security.manage");
                r.Add("Test.Clerk").Allow<RuleEmployee>(SpoOperations.Read).AllowOperation("sales.close");
                r.Add("Test.Chief").Implies("Test.Clerk");
                // Reads and writes every security class by type grant, without the right to change security data.
                var reader = r.Add("Test.Reader").Allow<SpoRole>(SpoOperations.All).Allow<SpoRoleImplies>(SpoOperations.All).Allow<SpoAccessRule>(SpoOperations.All)
                    .Allow<SpoOperationGrant>(SpoOperations.All).Allow<SpoSecuritySettings>(SpoOperations.All)
                    .Allow<SpoSecurityVersion>(SpoOperations.All);
                if (shape == SecurityCase.BuiltIn)
                    reader.Allow<SpoUser>(SpoOperations.All).Allow<SpoUserRole>(SpoOperations.All);
            });
        }).AddModule<RuleModelModule>().UseTrace(trace).Define();
        var provider = NewProvider();
        var factory = SpoDataLayers.Create(d => d.Default(definition, provider, provider.HasConnectionSource ? null : Db.ConnectionString, o => o.AllowSystemObjectSpace = true));
        var security = SpoSecurity.Create(definition, factory);
        await security.SeedRolesAsync(null);
        using var space = factory.CreateSystemObjectSpace("test");
        var x = Role(space, "Data.X");
        var y = Role(space, "Data.Y");
        Role(space, "Data.Z");
        var edge = space.CreateObject<SpoRoleImplies>();
        edge.Role = x;
        edge.ImpliedRole = y;
        var grant = space.CreateObject<SpoOperationGrant>();
        grant.Role = x;
        grant.Operation = "data.run";
        space.CreateObject<SpoSecuritySettings>();
        await space.CommitChangesAsync();
        return new Env(definition, factory, security);
    }

    private static SpoRole Role(ISpoObjectSpace space, string name)
    {
        var role = space.CreateObject<SpoRole>();
        role.Name = name;
        return role;
    }

    private static SpoRole Named(ISpoObjectSpace space, string name) => space.Query<SpoRole>().Single(r => r.Name == name);

    private static SpoRoleImplies EdgeFrom(ISpoObjectSpace space, string name)
    {
        var id = Named(space, name).Id;
        return space.Query<SpoRoleImplies>().Single(e => e.Role.Id == id);
    }

    private static SpoOperationGrant Grant(ISpoObjectSpace space, string operation) => space.Query<SpoOperationGrant>().Single(g => g.Operation == operation);

    private static void Edge(ISpoObjectSpace space, string from, string to)
    {
        var edge = space.CreateObject<SpoRoleImplies>();
        edge.Role = Named(space, from);
        edge.ImpliedRole = Named(space, to);
    }

    private static void Operation(ISpoObjectSpace space, string role, string name)
    {
        var grant = space.CreateObject<SpoOperationGrant>();
        grant.Role = Named(space, role);
        grant.Operation = name;
    }

    private static readonly Case[] Cases =
    [
        new(SpoSecurityException.CodeRoleLocked, s => Named(s, "Test.Clerk").Name = "Renamed", s => Named(s, "Data.Z").Name = "Renamed"),
        new(SpoSecurityException.CodeRoleLocked, s => s.Delete(Named(s, "Test.Manager")), s => s.Delete(Named(s, "Data.Z"))),
        new(SpoSecurityException.CodeRoleLocked, s => Edge(s, "Test.Clerk", "Data.Z"), s => Edge(s, "Data.Y", "Data.Z")),
        new(SpoSecurityException.CodeRoleLocked, s => s.Delete(EdgeFrom(s, "Test.Chief")), s => s.Delete(EdgeFrom(s, "Data.X"))),
        new(SpoSecurityException.CodeRoleLocked, s => Operation(s, "Test.Clerk", "data.other"), s => Operation(s, "Data.Z", "data.other")),
        new(SpoSecurityException.CodeRoleLocked, s => s.Delete(Grant(s, "sales.close")), s => s.Delete(Grant(s, "data.run"))),
        new(SpoSecurityException.RoleCycle, s => Edge(s, "Data.Y", "Data.X"), s => Edge(s, "Data.Y", "Data.Z")),
        new(SpoSecurityException.RoleDefinitionInvalid, s => EdgeFrom(s, "Data.X").ImpliedRole = Named(s, "Data.Z"), s => Edge(s, "Data.Z", "Data.Y")),
        new(SpoSecurityException.TenantMismatch,
            s => s.CreateObject<SpoSecuritySettings>().Tenant = Guid.CreateVersion7(),
            s => s.CreateObject<SpoSecuritySettings>().PasswordMinimumLength = 20),
        new(SpoSecurityException.TenantMismatch,
            s => s.Query<SpoSecuritySettings>().Single().Tenant = Guid.CreateVersion7(),
            s => s.Query<SpoSecuritySettings>().Single().PasswordMinimumLength = 20),
        new(SpoSecurityException.TenantMismatch,
            s => s.Query<SpoSecurityVersion>().Single().Tenant = Guid.CreateVersion7(),
            s => s.Query<SpoSecurityVersion>().Single().Counter += 10),
        new(SpoSecurityException.SecurityVersionInvalid,
            s => s.Query<SpoSecurityVersion>().Single().Counter -= 1,
            s => s.Query<SpoSecurityVersion>().Single().Counter += 10),
        new(SpoSecurityException.RoleNameCaseConflict, s => Role(s, "data.x"), s => Role(s, "Data.Free")),
    ];

    private async Task<SpoSecurityContext> ActorAsync(Env env, string role)
    {
        if (env.Definition.Options.ContextAdmission is SecurityRealm { IsExternal: true })
            return env.Security.CreateContext(new SpoExternalIdentity { UserId = "u-" + role, Roles = [role] });
        using var space = env.Factory.CreateSystemObjectSpace("test");
        var user = space.CreateObject<SpoUser>();
        user.UserName = "user-" + Guid.CreateVersion7().ToString("N");
        user.IsActive = true;
        var assignment = space.CreateObject<SpoUserRole>();
        assignment.User = user;
        assignment.Role = Named(space, role);
        await space.CommitChangesAsync();
        return await env.Security.CreateContextAsync(null, user.Id, user.SecurityStamp);
    }

    private static ISpoObjectSpace Open(Env env, SpoSecurityContext context) =>
        env.Factory.CreateObjectSpace(new SpoObjectSpaceOptions { Context = context });

    private async Task<Outcome> CommitAsync(ISpoObjectSpace space, bool async)
    {
        trace.Clear();
        SpoCommitRejectedException? rejected = null;
        try
        {
            if (async)
                await space.CommitChangesAsync();
            else
                space.CommitChanges();
        }
        catch (SpoCommitRejectedException error)
        {
            rejected = error;
        }
        return new Outcome(
            [.. rejected?.Rejections.Select(r => r.Code) ?? []],
            [.. rejected?.Rejections.Select(r => r.Message) ?? []],
            trace.Entries.Count(e => e.Id == SpoTraceEvent.CommandStart));
    }

    private async Task<Outcome> ChangeAsync(Env env, SpoSecurityContext actor, Action<ISpoObjectSpace> change, bool async)
    {
        using var space = Open(env, actor);
        change(space);
        return await CommitAsync(space, async);
    }

    private static void Denied(Outcome outcome) => Assert.Equal([SpoSecurityException.SecurityDataDenied], outcome.Codes);

    [ConformanceTheory]
    [InlineData(SecurityCase.External, true)]
    [InlineData(SecurityCase.External, false)]
    [InlineData(SecurityCase.BuiltIn, true)]
    [InlineData(SecurityCase.BuiltIn, false)]
    public async Task ACallerWithoutTheRightLearnsNothingFromTheRejection(SecurityCase shape, bool async)
    {
        using var env = await MakeAsync(shape);
        var reader = await ActorAsync(env, "Test.Reader");
        var manager = await ActorAsync(env, "Test.Manager");
        for (var i = 0; i < Cases.Length; i++)
        {
            var test = Cases[i];
            var whenTrue = await ChangeAsync(env, reader, test.True, async);
            var whenFalse = await ChangeAsync(env, reader, test.False, async);
            Denied(whenTrue);
            Denied(whenFalse);
            Assert.Equal(whenFalse.Messages, whenTrue.Messages);
            Assert.True(whenFalse.Statements == whenTrue.Statements, $"case {i} ({test.Code}): {whenTrue.Statements} statements, {whenFalse.Statements} without the fact");

            var managed = await ChangeAsync(env, manager, test.True, async);
            Assert.True(managed.Codes.Contains(test.Code), $"case {i}: a caller with the right got {string.Join(",", managed.Codes)}, not {test.Code}");
        }
    }

    [ConformanceTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AnAssignmentTellsNoStoredUserToACallerWithoutTheRight(bool async)
    {
        using var env = await MakeAsync(SecurityCase.BuiltIn);
        Guid assignment, other;
        using (var setup = env.Factory.CreateSystemObjectSpace("test"))
        {
            var first = setup.CreateObject<SpoUser>();
            first.UserName = "first";
            var second = setup.CreateObject<SpoUser>();
            second.UserName = "second";
            var link = setup.CreateObject<SpoUserRole>();
            link.User = first;
            link.Role = Named(setup, "Data.X");
            await setup.CommitChangesAsync();
            (assignment, other) = (link.Id, second.Id);
        }
        Action<ISpoObjectSpace> repoint = s => s.GetObjectByKey<SpoUserRole>(assignment)!.User = s.GetObjectByKey<SpoUser>(other)!;
        Action<ISpoObjectSpace> change = s => s.GetObjectByKey<SpoUserRole>(assignment)!.Role = Named(s, "Data.Y");
        var reader = await ActorAsync(env, "Test.Reader");

        var whenTrue = await ChangeAsync(env, reader, repoint, async);
        var whenFalse = await ChangeAsync(env, reader, change, async);
        Denied(whenTrue);
        Denied(whenFalse);
        Assert.Equal(whenFalse.Messages, whenTrue.Messages);
        Assert.Equal(whenFalse.Statements, whenTrue.Statements);
        Assert.Contains(SpoSecurityException.AssignmentUserImmutable, (await ChangeAsync(env, await ActorAsync(env, "Test.Manager"), repoint, async)).Codes);
    }

    [ConformanceTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ARefusedProtectedFieldIsNamedByItsOwnRejection(bool async)
    {
        using var env = await MakeAsync(SecurityCase.External);
        using var space = Open(env, await ActorAsync(env, "Test.Reader"));
        var field = space.CreateObject<SpoProtectedField>();
        field.EntityId = RuleEmployee.SpoMetadata.Id.Value;
        field.FieldNumber = 1;

        var error = await Assert.ThrowsAsync<SpoCommitRejectedException>(async () =>
        {
            if (async)
                await space.CommitChangesAsync();
            else
                space.CommitChanges();
        });
        var rejection = Assert.Single(error.Rejections);
        Assert.Equal(SpoSecurityException.SecurityDataDenied, rejection.Code);
        Assert.Same(field, rejection.Entity);
    }

    [ConformanceTheory]
    [InlineData(SecurityCase.External)]
    [InlineData(SecurityCase.BuiltIn)]
    public async Task AChildObjectSpaceAsksForTheRightFirstToo(SecurityCase shape)
    {
        using var env = await MakeAsync(shape);
        foreach (var (role, expected) in new[] { ("Test.Reader", SpoSecurityException.SecurityDataDenied), ("Test.Manager", SpoSecurityException.CodeRoleLocked) })
        {
            using var space = Open(env, await ActorAsync(env, role));
            using var child = space.CreateNestedObjectSpace();
            Named(child, "Test.Clerk").Name = "Renamed";
            var outcome = await CommitAsync(child, async: true);
            Assert.Equal([expected], outcome.Codes);
        }
    }

    [ConformanceTheory]
    [InlineData(SecurityCase.External, true)]
    [InlineData(SecurityCase.External, false)]
    [InlineData(SecurityCase.BuiltIn, true)]
    [InlineData(SecurityCase.BuiltIn, false)]
    public async Task ANonPersistentObjectSpaceAsksForTheRightThroughItsLink(SecurityCase shape, bool async)
    {
        using var env = await MakeAsync(shape);
        foreach (var (name, codes) in new (string, string[])[]
            { ("Test.Admin", []), ("Test.Manager", []), ("Test.Reader", [SpoSecurityException.SecurityDataDenied]) })
        {
            using var owner = Open(env, await ActorAsync(env, name));
            using var space = owner.CreateNonPersistentObjectSpace();
            Role(space, "Data.Memory");
            Assert.Equal(codes, (await CommitAsync(space, async)).Codes);
        }
    }
}
