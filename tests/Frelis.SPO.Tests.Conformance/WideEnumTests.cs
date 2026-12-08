using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Core.Model;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

public enum WeLongKind : long
{
    Zero = 0L,
    Low = 1L,
    Max = long.MaxValue,
}

public enum WeUIntKind : uint
{
    Zero = 0U,
    Low = 1U,
    Max = uint.MaxValue,
}

[SpoEntity("c4e8a1b2-9d3f-4e5a-8b7c-6d5e4f3a2b10")]
public partial class WeRecord : SPOBaseObject
{
    [SpoField(1)] public WeLongKind LongKind { get => field; set => SetPropertyValue(nameof(LongKind), ref field, value); }
    [SpoField(2)] public WeUIntKind UIntKind { get => field; set => SetPropertyValue(nameof(UIntKind), ref field, value); }
}

public sealed class WideEnumModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [WeRecord.SpoMetadata];
}

public abstract class WideEnumTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private SpoModel Model() => new SpoModelBuilder().AddModule<WideEnumModule>().Build(NewProvider());

    [ConformanceFact]
    public void LongAndUIntBackedEnumsRoundTripOnInsertAndUpdate()
    {
        var model = Model();
        Guid id;

        using (var space = model.OpenObjectSpace(Db))
        {
            var record = space.CreateObject<WeRecord>();
            record.LongKind = WeLongKind.Max;
            record.UIntKind = WeUIntKind.Max;
            id = record.Id;
            space.CommitChanges();
        }

        using (var space = model.OpenObjectSpace(Db))
        {
            var loaded = space.GetObjectByKey<WeRecord>(id)!;
            Assert.NotNull(loaded);
            Assert.Equal(WeLongKind.Max, loaded.LongKind);
            Assert.Equal(WeUIntKind.Max, loaded.UIntKind);

            loaded.LongKind = WeLongKind.Low;
            loaded.UIntKind = WeUIntKind.Low;
            space.CommitChanges();
        }

        using (var space = model.OpenObjectSpace(Db))
        {
            var updated = space.GetObjectByKey<WeRecord>(id)!;
            Assert.NotNull(updated);
            Assert.Equal(WeLongKind.Low, updated.LongKind);
            Assert.Equal(WeUIntKind.Low, updated.UIntKind);

            updated.LongKind = WeLongKind.Max;
            updated.UIntKind = WeUIntKind.Max;
            space.CommitChanges();
        }

        using (var space = model.OpenObjectSpace(Db))
        {
            var final = space.GetObjectByKey<WeRecord>(id)!;
            Assert.NotNull(final);
            Assert.Equal(WeLongKind.Max, final.LongKind);
            Assert.Equal(WeUIntKind.Max, final.UIntKind);
        }
    }
}
