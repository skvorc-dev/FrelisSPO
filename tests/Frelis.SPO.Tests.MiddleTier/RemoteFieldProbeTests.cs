using System.Buffers.Binary;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Files;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Core.Diagnostics;
using Frelis.SPO.Core.Files;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.Protection;
using Frelis.SPO.Core.Query;
using Frelis.SPO.Core.Remote;
using Frelis.SPO.MiddleTier;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Frelis.SPO.Tests.MiddleTier;

[SpoEntity("01a9b6c0-3f21-7c4d-8e5a-2b7d9f1c0b01")]
public partial class FpPerson : SPOBaseObject
{
    [SpoField(1)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";
    [SpoField(2), SpoPrivacy(Searchable = true)] public string Pin { get => GetPropertyValue(nameof(Pin), ref field); set => SetPropertyValue(nameof(Pin), ref field, value); } = "";
    [SpoField(3), SpoPrivacy] public string? Secret { get => field; set => SetPropertyValue(nameof(Secret), ref field, value); }
}

[SpoEntity("01a9b6c0-3f21-7c4d-8e5a-2b7d9f1c0b02")]
public partial class FpCard : SPOBaseObject
{
    [SpoField(1)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";
    [SpoField(2), SpoAssociation("FpCard-Scan")] public partial SpoFile? Scan { get; set; }
}

[SpoEntity("01a9b6c0-3f21-7c4d-8e5a-2b7d9f1c0b03")]
public partial class FpStaff : SPOLiteObject<int>
{
    [SpoField(1)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";
    [SpoField(2)] public int Salary { get => GetPropertyValue(nameof(Salary), ref field); set => SetPropertyValue(nameof(Salary), ref field, value); }
}

[SpoEntity("01a9b6c0-3f21-7c4d-8e5a-2b7d9f1c0b04"), SpoMapInheritance(SpoInheritance.ParentTable)]
public partial class FpBoss : FpStaff
{
    [SpoField(3)] public int Level { get => field; set => SetPropertyValue(nameof(Level), ref field, value); }
}

public sealed class FpStaffModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [FpStaff.SpoMetadata, FpBoss.SpoMetadata];
}

public sealed class FpPersonModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [FpPerson.SpoMetadata];
}

public sealed class FpCardModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [FpCard.SpoMetadata];
}

public enum FpStores
{
    Main,
}

/// <summary>Requests written by hand, not by the client library: what the rules withhold is refused, whatever shape asks for it.</summary>
public sealed class RemoteFieldProbeTests
{
    private sealed class Root : ISpoTenantKeyProvider
    {
        public byte[]? GetRootKey(Guid tenantId) => [.. Enumerable.Range(41, 32).Select(i => (byte)i)];

        public ValueTask<byte[]?> GetRootKeyAsync(Guid tenantId, CancellationToken cancellationToken = default) => ValueTask.FromResult(GetRootKey(tenantId));
    }

    private sealed class Deny(Guid type, string field) : ISpoFieldAccess
    {
        public SpoFieldGrant Grant(EntityMetadata entity, PropertyMetadata property, SpoOperation operation, ISpoExecutionContext context) =>
            context.UserId is not null && entity.Id.Value == type && property.ClrName == field ? SpoFieldGrant.Denied : SpoFieldGrant.Granted;
    }

    private sealed class PieceReads : ISpoTrace
    {
        private int count;

        public int Count => Volatile.Read(ref count);

        public bool IsActive => true;

        public void CommandStart(SpoTraceCommand command)
        {
            if (command.Sql.StartsWith("SELECT", StringComparison.Ordinal) && command.Sql.Contains("piece", StringComparison.OrdinalIgnoreCase))
                Interlocked.Increment(ref count);
        }

        public void FirstRow(SpoTraceCommand command)
        {
        }

        public void CommandFinish(SpoTraceCommand command)
        {
        }

        public void Error(SpoTraceEvent id, SpoTraceCommand? command, Type exception)
        {
        }

        public void Message(SpoTraceEvent id, string message)
        {
        }
    }

    private static int Number(EntityMetadata entity, string name) => entity.Properties.First(p => p.ClrName == name).Number;

    private static JsonElement Json(SpoFilter filter)
    {
        using var document = JsonDocument.Parse(filter.ToJson());
        return document.RootElement.Clone();
    }

    private static Task<(int Status, SpoWireError? Error, string Body)> ReadAsync(TestServerHost host, SpoRemoteQuery query) =>
        host.SendAsync(host.Request(SpoWireProtocol.ReadRoute, TestServerHost.Json(new SpoRemoteQueryRead { Query = query }, SpoWireJsonContext.Default.SpoRemoteRead)));

    private static async Task<TestServerHost> PeopleAsync(ISpoFieldAccess? access = null)
    {
        var definition = new SpoModelBuilder().AddModule<FpPersonModule>().UseMiddleTierRequestLog().UseTenantKeys(new Root()).Define();
        var host = await TestServerHost.StartAsync(o => o.Expose<FpPerson>(), definition: definition, layer: o =>
        {
            if (access is not null)
                o.DataLayer.UseFieldAccess(access);
        });
        await using var scope = host.App.Services.CreateAsyncScope();
        var space = scope.ServiceProvider.GetRequiredService<ISpoObjectSpace>();
        var person = space.CreateObject<FpPerson>();
        (person.Name, person.Pin, person.Secret) = ("ann", "4711", "s3cret");
        await space.CommitChangesAsync();
        return host;
    }

    [Fact]
    public async Task AWithheldSearchableFieldIsNotProbedByEqualityOrMembership()
    {
        await using var host = await PeopleAsync(new Deny(FpPerson.SpoMetadata.Id.Value, nameof(FpPerson.Pin)));
        foreach (var text in new[] { "Pin eq '4711'", "Pin ne '4711'", "Pin in ('4711','0000')", "Name eq 'ann' and not (Pin eq '0000')" })
        {
            var (status, error, _) = await ReadAsync(host, new SpoRemoteQuery { Entity = FpPerson.SpoMetadata.Id.Value, Filter = Json(SpoFilter.Parse<FpPerson>(text)) });
            Assert.Equal((403, "SPO1169"), (status, error?.Code));
        }
    }

    [Fact]
    public async Task AProtectedFieldIsNeverProjected()
    {
        await using var host = await PeopleAsync();
        foreach (var field in new[] { nameof(FpPerson.Secret), nameof(FpPerson.Pin) })
        {
            var (status, error, body) = await ReadAsync(host, new SpoRemoteQuery { Entity = FpPerson.SpoMetadata.Id.Value, Select = [[Number(FpPerson.SpoMetadata, field)]] });
            Assert.Equal((400, "SPO1013"), (status, error?.Code));
            Assert.DoesNotContain("values", body, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task AFieldWithheldOnADerivedClassIsNotAggregatedThroughItsBase()
    {
        var definition = new SpoModelBuilder().AddModule<FpStaffModule>().UseMiddleTierRequestLog().Define();
        await using var host = await TestServerHost.StartAsync(o => o.Expose<FpStaff>().Expose<FpBoss>(), definition: definition,
            layer: o => o.DataLayer.UseFieldAccess(new Deny(FpBoss.SpoMetadata.Id.Value, nameof(FpStaff.Salary))));
        await using (var scope = host.App.Services.CreateAsyncScope())
        {
            var seed = scope.ServiceProvider.GetRequiredService<ISpoObjectSpace>();
            var boss = seed.CreateObject<FpBoss>(2);
            (boss.Name, boss.Salary, boss.Level) = ("boss", 987654, 9);
            await seed.CommitChangesAsync();
        }
        foreach (var terminal in new[] { SpoRemoteTerminal.Max, SpoRemoteTerminal.Min, SpoRemoteTerminal.Sum, SpoRemoteTerminal.Average })
        {
            var (status, error, body) = await host.SendAsync(host.Request(SpoWireProtocol.ScalarRoute, TestServerHost.Json(new SpoRemoteScalar
            {
                Query = new SpoRemoteQuery { Entity = FpStaff.SpoMetadata.Id.Value, Terminal = terminal, TerminalPath = [Number(FpStaff.SpoMetadata, nameof(FpStaff.Salary))] },
            }, SpoWireJsonContext.Default.SpoRemoteScalar)));
            Assert.Equal((403, "SPO1169"), (status, error?.Code));
            Assert.DoesNotContain("987654", body, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task AFieldTheCallerMayNotWriteIsRefusedByTheCommitAndNotBeforeIt()
    {
        var definition = new SpoModelBuilder().AddModule<FpStaffModule>().UseMiddleTierRequestLog().Define();
        await using var host = await TestServerHost.StartAsync(o => o.Expose<FpStaff>(), definition: definition,
            layer: o => o.DataLayer.UseFieldAccess(new Deny(FpStaff.SpoMetadata.Id.Value, nameof(FpStaff.Salary))));
        await using (var scope = host.App.Services.CreateAsyncScope())
        {
            var seed = scope.ServiceProvider.GetRequiredService<ISpoObjectSpace>();
            var ann = seed.CreateObject<FpStaff>(1);
            (ann.Name, ann.Salary) = ("ann", 10);
            await seed.CommitChangesAsync();
        }
        var staff = FpStaff.SpoMetadata.Id.Value;
        var name = Number(FpStaff.SpoMetadata, nameof(FpStaff.Name));
        var salary = Number(FpStaff.SpoMetadata, nameof(FpStaff.Salary));
        SpoChangeUpdate Update(int key, int field, object value) =>
            new() { Entity = staff, Key = SpoWireValue.From(key), Fields = [CommitWire.Field(field, value)] };

        // A row that is not there answers alike for both fields.
        var (openStatus, open) = await CommitWire.FailAsync(host, CommitWire.Of(Update(99, name, "x")));
        var (deniedStatus, denied) = await CommitWire.FailAsync(host, CommitWire.Of(Update(99, salary, 1)));
        Assert.Equal((openStatus, open?.Code), (deniedStatus, denied?.Code));
        Assert.NotEqual(403, deniedStatus);
        // The stored value and the value a new object has are refused like any other.
        var (updateStatus, update) = await CommitWire.FailAsync(host, CommitWire.Of(Update(1, salary, 10)));
        Assert.Equal((403, "SPO1168"), (updateStatus, update?.Code));
        var insert = new SpoChangeInsert { Entity = staff, Key = SpoWireValue.From(2), Fields = [CommitWire.Field(name, "bob"), CommitWire.Field(salary, 0)] };
        var (insertStatus, inserted) = await CommitWire.FailAsync(host, CommitWire.Of(insert));
        Assert.Equal((403, "SPO1168"), (insertStatus, inserted?.Code));
    }

    [Fact]
    public async Task AnUploadNamedByTwoEntriesIsRefusedBeforeItsContentIsRead()
    {
        var trace = new PieceReads();
        var definition = new SpoModelBuilder().AddModule<FpCardModule>().UseMiddleTierRequestLog().UseTrace(trace)
            .UseFileStorage<FpStores>(f => f.AddDatabase(FpStores.Main).Default(FpStores.Main)).Define();
        await using var host = await TestServerHost.StartAsync(o => o.Expose<FpCard>().Expose<SpoFile>(), definition: definition);
        var file = SpoFile.SpoMetadata.Id.Value;
        var head = SpoWireJson.Write(new SpoRemoteUploadRequest { Entity = file, FileName = "a.bin" }, SpoWireJsonContext.Default.SpoRemoteUploadRequest);
        var body = new byte[4 + head.Length + 1024];
        BinaryPrimitives.WriteInt32BigEndian(body, head.Length);
        head.CopyTo(body, 4);
        var request = host.Request(SpoWireProtocol.UploadRoute);
        request.Content = new ByteArrayContent(body);
        request.Content.Headers.ContentType = new MediaTypeHeaderValue(SpoWireProtocol.UploadMediaType);
        var (uploaded, _, text) = await host.SendAsync(request);
        Assert.Equal(200, uploaded);
        var upload = SpoWireJson.Read(Encoding.UTF8.GetBytes(text), SpoWireJsonContext.Default.SpoRemoteUploadAnswer).Upload;
        var before = trace.Count;

        var changes = new SpoChangeSet
        {
            RequestId = Guid.CreateVersion7(),
            Entries = [.. Enumerable.Range(0, 2).Select(_ => (SpoRemoteChange)new SpoChangeInsert { Entity = file, Key = SpoWireValue.From(Guid.CreateVersion7()), Upload = upload, Fields = [] })],
        };
        var (status, _, _) = await host.SendAsync(host.Request(SpoWireProtocol.CommitRoute, TestServerHost.Json(changes, SpoWireJsonContext.Default.SpoChangeSet)));

        Assert.Equal(400, status);
        Assert.Equal(before, trace.Count);
    }
}
