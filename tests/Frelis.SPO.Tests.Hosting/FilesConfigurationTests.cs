using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Frelis.SPO.Abstractions.Files;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Core.Files;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Hosting;
using Xunit;

namespace Frelis.SPO.Tests.Hosting;

public enum HsStores { Main, Archive }

/// <summary>The section <c>Spo:Files</c> and the <c>AddSpo</c> overload with a model builder (card P1.F5d.13).</summary>
public sealed class FilesConfigurationTests
{
    private const string Marker = "MARKER7C41";

    private static readonly string Folder = Path.Combine(Path.GetTempPath(), "spo-files-config-" + Guid.NewGuid().ToString("N"));

    private static IConfiguration Config(params (string Key, string? Value)[] values) =>
        new ConfigurationBuilder().AddInMemoryCollection(values.Select(v => new KeyValuePair<string, string?>(v.Key, v.Value))).Build();

    private static SpoModelBuilder Builder(Action<SpoFileStorageBuilder>? files = null) =>
        new SpoModelBuilder().AddModule<HostingModule>().UseFileStorage<HsStores>(f =>
        {
            f.AddDatabase(HsStores.Main).Default(HsStores.Main);
            files?.Invoke(f);
        });

    private static FilesModule Module(SpoModelBuilder builder, IConfiguration configuration)
    {
        var services = new ServiceCollection().AddSpo(builder, configuration);
        using var provider = services.BuildServiceProvider();
        return provider.GetRequiredService<SpoModelDefinition>().Modules.OfType<FilesModule>().Single();
    }

    private static bool SoftDeleteOn(FilesModule module, EntityMetadata root) =>
        module.Entities.Single(e => e.Id == root.Id).Indexes.Single(static i => i.IsUnique).Condition == SpoIndexCondition.NotDeleted;

    private static SpoConfigurationException Fails(Action action, string code)
    {
        var error = Assert.Throws<SpoConfigurationException>(action);
        Assert.Equal(code, error.Code);
        Assert.DoesNotContain(Marker, error.Message, StringComparison.Ordinal);
        return error;
    }

    [Fact]
    public void EveryKeyIsReadInAnyCase()
    {
        var module = Module(Builder(), Config(
            ("spo:FILES:maxsize", "20MB"), ("Spo:Files:MaxPixels", "1000"), ("Spo:Files:AllowedTypes:0", "image/*"), ("Spo:Files:AllowedTypes:1", "application/pdf"),
            ("Spo:Files:StagingRoot", Path.Combine(Folder, "staging")), ("Spo:Files:Stores:archive:Root", Path.Combine(Folder, "archive")),
            ("Spo:Files:SoftDelete:file", "false"), ("Spo:Files:SoftDelete:Image", "true"), ("Spo:Files:Versioning:File", "false"), ("Spo:Files:Versioning:IMAGE", "true")));

        var storage = module.Storage;
        Assert.Equal(20L << 20, storage.Limits.MaxSize);
        Assert.Equal(1000, storage.Limits.MaxPixels);
        Assert.True(storage.Limits.Allows("image/png"));
        Assert.True(storage.Limits.Allows("application/pdf"));
        Assert.False(storage.Limits.Allows("text/plain"));
        Assert.Equal(Path.Combine(Folder, "staging"), storage.StagingFolder);
        Assert.Contains("Archive", storage.Stores!.External.Select(static e => e.Name));
        Assert.False(SoftDeleteOn(module, SpoFile.SpoMetadata));
        Assert.True(SoftDeleteOn(module, SpoImage.SpoMetadata));
    }

    [Fact]
    public void NoFilesSectionChangesNothing()
    {
        var module = Module(Builder(), Config(("Spo:Mode", "Direct")));

        Assert.Null(module.Storage.Limits.MaxSize);
        Assert.Null(module.Storage.StagingFolder);
        Assert.True(SoftDeleteOn(module, SpoFile.SpoMetadata));
    }

    [Theory]
    [InlineData(true, false, true)]
    [InlineData(false, true, false)]
    public void TheCodeWinsOverTheConfigurationAndTheConfigurationOverTheModel(bool code, bool configured, bool expected)
    {
        var module = Module(Builder(f => f.SoftDelete<SpoFile>(code)), Config(("Spo:Files:SoftDelete:File", configured.ToString())));

        Assert.Equal(expected, SoftDeleteOn(module, SpoFile.SpoMetadata));
    }

    [Fact]
    public void TheConfigurationWinsOverTheModelWideSwitch()
    {
        var builder = Builder().UseSoftDelete(true);

        var module = Module(builder, Config(("Spo:Files:SoftDelete:Image", "false")));

        Assert.False(SoftDeleteOn(module, SpoImage.SpoMetadata));
        Assert.True(SoftDeleteOn(module, SpoFile.SpoMetadata));
    }

    [Fact]
    public void LimitsOnlyAddUpSoTheStricterOfCodeAndConfigurationHolds()
    {
        var module = Module(Builder(f => f.MaxSize("1MB").StagingFolder(Path.Combine(Folder, "own"))),
            Config(("Spo:Files:MaxSize", "20MB"), ("Spo:Files:StagingRoot", Path.Combine(Folder, "theirs"))));

        Assert.Equal(1L << 20, module.Storage.Limits.MaxSize);
        Assert.Equal(Path.Combine(Folder, "own"), module.Storage.StagingFolder); // the code's folder stays
    }

    [Fact]
    public void AStoreTheCodeRegisteredKeepsItsRoot()
    {
        var module = Module(Builder(f => f.AddFileSystem(HsStores.Archive, Path.Combine(Folder, "code"))),
            Config(("Spo:Files:Stores:Archive:Root", Path.Combine(Folder, "config"))));

        var archive = Assert.Single(module.Storage.Stores!.External);
        Assert.Equal(Path.Combine(Folder, "code"), ((FileSystemFileStore)archive.External!).Root);
    }

    [Theory]
    [InlineData("Spo:Files:MaxSise", "Spo:Files:MaxSise")]
    [InlineData("Spo:Files:SoftDelete:Photo", "Spo:Files:SoftDelete:Photo")]
    [InlineData("Spo:Files:Stores:Nowhere:Root", "Spo:Files:Stores:Nowhere")]
    [InlineData("Spo:Files:Stores:Archive:Path", "Spo:Files:Stores:Archive:Path")]
    [InlineData("Spo:Files:MaxSize:Deep", "Spo:Files:MaxSize:Deep")]
    public void ATypoFailsStartupAndNamesTheKey(string key, string path)
    {
        var error = Fails(() => Module(Builder(), Config((key, Marker))), SpoConfigurationException.UnknownKey);

        Assert.Equal(path, error.Key);
    }

    [Theory]
    [InlineData("MaxSize")]
    [InlineData("MaxPixels")]
    [InlineData("SoftDelete:File")]
    [InlineData("AllowedTypes")]
    [InlineData("StagingRoot")]
    [InlineData("Stores:Archive:Root")]
    public void AValueThatCannotBeReadFailsStartupWithoutShowingIt(string key)
    {
        var error = Fails(() => Module(Builder(), Config(("Spo:Files:" + key, Marker))), SpoConfigurationException.ValueInvalid);

        Assert.Equal("Spo:Files:" + key, error.Key);
    }

    [Fact]
    public void AValueWhereTheSectionIsExpectedFails()
    {
        Fails(() => Module(Builder(), Config(("Spo:Files", Marker))), SpoConfigurationException.ValueInvalid);
        Fails(() => Module(Builder(), Config(("Spo:Files:Stores", Marker))), SpoConfigurationException.ValueInvalid);
    }

    [Fact]
    public void ASectionForAModelWithoutFileStorageFailsStartup()
    {
        var builder = new SpoModelBuilder().AddModule<HostingModule>();

        var error = Fails(() => new ServiceCollection().AddSpo(builder, Config(("Spo:Files:MaxSize", "1MB"))), SpoConfigurationException.UnknownKey);

        Assert.Equal("Spo:Files", error.Key);
    }

    [Fact]
    public void ADefinitionMadeEarlierRefusesTheSectionRatherThanIgnoringIt()
    {
        var definition = Builder().Define();
        var services = new ServiceCollection().AddSpo(definition, Config(("Spo:Files:MaxSize", "1MB")));
        using var provider = services.BuildServiceProvider();

        var error = Fails(() => provider.GetRequiredService<Frelis.SPO.Abstractions.ObjectSpace.ISpoObjectSpaceFactory>(), SpoConfigurationException.UnknownKey);

        Assert.Equal("Spo:Files", error.Key);
    }

    [Fact]
    public void ANamedLayerReadsItsOwnFilesSection()
    {
        var services = new ServiceCollection().AddSpo("Docs", Builder(), Config(("Spo:Docs:Files:MaxSize", "2KB")));
        using var provider = services.BuildServiceProvider();

        var module = provider.GetRequiredKeyedService<SpoModelDefinition>("Docs").Modules.OfType<FilesModule>().Single();

        Assert.Equal(2048L, module.Storage.Limits.MaxSize);
    }
}
