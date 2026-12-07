using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Xunit;

namespace Frelis.SPO.Tests.Unit.Remote;

[SpoDatabaseKey]
[SpoEntity("9b1c4e20-6a7d-4f31-8c52-1d0e9a7b3c41")]
public partial class RdTicket : SPOLiteObject<int>;

public sealed class RdModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [RdTicket.SpoMetadata];
}

/// <summary>A client of a middle tier and a key the database generates (card P1.F20.2a, D-135).</summary>
public sealed class RemoteDatabaseKeyTests
{
    [Fact]
    public void AClientCannotCreateAnObjectWhoseKeyTheServersDatabaseGenerates()
    {
        var (space, remote) = RemoteTestKit.Open(new SpoModelBuilder().AddModule<RdModule>().Define().BindRemote());
        using (space)
        {
            var error = Assert.Throws<SpoObjectSpaceException>(() => space.CreateObject<RdTicket>());

            Assert.Equal("SPO1498", error.Code);
            Assert.Contains(nameof(RdTicket), error.Message, StringComparison.Ordinal);
            Assert.Empty(space.ModifiedObjects);
        }
    }
}
