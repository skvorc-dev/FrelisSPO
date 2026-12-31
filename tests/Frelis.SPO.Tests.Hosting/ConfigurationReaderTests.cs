using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.Protection;
using Frelis.SPO.Hosting;
using Xunit;

namespace Frelis.SPO.Tests.Hosting;

/// <summary>The configuration reader of <c>AddSpo</c>: one test per key, in mixed case, and the startup errors (card P1.F9.3a).</summary>
public sealed class ConfigurationReaderTests
{
    private const string Marker = "MARKER5E2D";

    private static IConfiguration Config(params (string Key, string? Value)[] values) =>
        new ConfigurationBuilder().AddInMemoryCollection(values.Select(v => new KeyValuePair<string, string?>(v.Key, v.Value))).Build();

    private static SpoHostingOptions Read(IConfiguration configuration, string section = "Spo")
    {
        SpoHostingOptions? seen = null;
        new ServiceCollection().AddSpo(HostingModel.Definition(), configuration, section, o => seen = o);
        return seen!; // Safe: configure always runs.
    }

    // The factory is built when it is first resolved; unknown keys and provider errors show there.
    private static IReadOnlyList<string> Build(IConfiguration configuration, Action<IServiceCollection>? more = null)
    {
        var services = new ServiceCollection().AddSpo(HostingModel.Definition(), configuration);
        more?.Invoke(services);
        using var provider = services.BuildServiceProvider();
        return provider.GetRequiredService<ISpoObjectSpaceFactory>().DataLayers;
    }

    private static SpoConfigurationException Fails(Action action, string code)
    {
        var error = Assert.Throws<SpoConfigurationException>(action);
        Assert.Equal(code, error.Code);
        Assert.DoesNotContain(Marker, error.Message, StringComparison.Ordinal);
        return error;
    }

    [Fact]
    public void ModeDirectIsAcceptedInAnyCase() => Read(Config(("SPO:mODE", "dIRECT")));

    [Fact]
    public void ModeRemoteIsTheReservedError()
    {
        var error = Fails(() => Read(Config(("spo:Mode", "Remote"))), SpoConfigurationException.RemoteNotAvailable);
        Assert.Equal("Spo:Mode", error.Key); // the section as asked for, then the key as written
    }

    [Fact]
    public void AnotherModeIsAValueError()
    {
        var error = Fails(() => Read(Config(("Spo:Mode", Marker))), SpoConfigurationException.ValueInvalid);
        Assert.Contains("Direct", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void DatabaseIsReadInAnyCase() => Assert.Equal("sqlite", Read(Config(("Spo:DATABASE", "sqlite"))).Database);

    [Fact]
    public void ConnectionStringIsReadInAnyCase() =>
        Assert.Equal("Data Source=:memory:", Read(Config(("Spo:connectionstring", "Data Source=:memory:"))).ConnectionString);

    [Fact]
    public void ConnectionStringNameResolvesFromTheRootsConnectionStrings()
    {
        var options = Read(Config(("Spo:ConnectionStringNAME", "Main"), ("ConnectionStrings:Main", "Data Source=" + Marker)));

        Assert.Equal("Data Source=" + Marker, options.ConnectionString);
    }

    [Fact]
    public void AMissingConnectionStringNameIsATypedErrorNamingTheKey()
    {
        var error = Fails(() => Read(Config(("Spo:ConnectionStringName", Marker))), SpoConfigurationException.ConnectionStringNameMissing);

        Assert.Equal("Spo:ConnectionStringName", error.Key);
        Assert.Contains("Spo:ConnectionStringName", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ConnectionStringAndItsNameTogetherAreAnError()
    {
        var error = Fails(() => Read(Config(("Spo:ConnectionString", Marker), ("Spo:ConnectionStringName", "Main"), ("ConnectionStrings:Main", Marker))),
            SpoConfigurationException.ConnectionStringTwice);

        Assert.Contains("Spo:ConnectionString", error.Message, StringComparison.Ordinal);
        Assert.Contains("Spo:ConnectionStringName", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void SchemaModeIsReadByNameInAnyCase() => Assert.Equal(SpoSchemaMode.RequireCurrent, Read(Config(("Spo:schemamode", "requirecurrent"))).SchemaMode);

    [Theory]
    [InlineData("1")]
    [InlineData("Sometimes")]
    public void ASchemaModeThatIsNotANameIsAValueErrorThatListsTheNames(string value)
    {
        var error = Fails(() => Read(Config(("Spo:SchemaMode", value))), SpoConfigurationException.ValueInvalid);

        Assert.Contains("CheckOnly", error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("00:00:10", 10_000)]
    [InlineData("1.00:00:00", 86_400_000)]
    [InlineData("00:00:00.5", 500)]
    public void LockWaitIsReadInTheConstantFormat(string text, int milliseconds) =>
        Assert.Equal(TimeSpan.FromMilliseconds(milliseconds), Read(Config(("Spo:LOCKwait", text))).LockWait);

    [Theory]
    [InlineData("10")]
    [InlineData("10s")]
    [InlineData("00:00:10,5")]
    [InlineData("-00:00:01")]
    [InlineData("30.00:00:00")]
    public void ALockWaitInAnotherFormatOrOutOfRangeIsAValueErrorWithTheFormat(string text)
    {
        var error = Fails(() => Read(Config(("Spo:LockWait", text))), SpoConfigurationException.ValueInvalid);

        Assert.Contains("hh:mm:ss", error.Message, StringComparison.Ordinal);
        Assert.Equal("Spo:LockWait", error.Key);
    }

    [Fact]
    public void ExplicitLoadingIsReadInAnyCase() => Assert.True(Read(Config(("Spo:explicitLOADING", "TRUE"))).ExplicitLoading);

    [Fact]
    public void AnExplicitLoadingThatIsNotABooleanIsAValueError() =>
        Fails(() => Read(Config(("Spo:ExplicitLoading", "yes" + Marker))), SpoConfigurationException.ValueInvalid);

    [Fact]
    public void AllowSystemObjectSpaceIsOffByDefaultAndReadInAnyCase()
    {
        Assert.False(Read(Config(("Spo:Database", "sqlite"))).AllowSystemObjectSpace);
        Assert.True(Read(Config(("Spo:allowSYSTEMobjectspace", "TRUE"))).AllowSystemObjectSpace);
        Assert.False(Read(Config(("Spo:AllowSystemObjectSpace", "false"))).AllowSystemObjectSpace);
    }

    [Fact]
    public void AnAllowSystemObjectSpaceThatIsNotABooleanIsAValueError() =>
        Fails(() => Read(Config(("Spo:AllowSystemObjectSpace", "yes" + Marker))), SpoConfigurationException.ValueInvalid);

    [Fact]
    public void OptionsArePassedToTheProviderAsTheyAre()
    {
        var options = Read(Config(("Spo:OPTIONS:SchemaChangeCounter", "true")));

        Assert.Equal("true", options.ProviderOptions["schemachangecounter"]);
    }

    [Fact]
    public void AConnectionStringUnderOptionsAndAtTheLayerIsAnError() =>
        Fails(() => Read(Config(("Spo:ConnectionString", Marker), ("Spo:Options:ConnectionString", Marker))), SpoConfigurationException.ConnectionStringTwice);

    [Fact]
    public void AnEmptyValueCountsAsNotSet() => Assert.Null(Read(Config(("Spo:Database", ""))).Database);

    [Fact]
    public void ATypoKeyFailsStartupNamingIt()
    {
        var error = Fails(() => Build(Config(("Spo:Database", "sqlite"), ("Spo:ConnectionString", "Data Source=:memory:"), ("Spo:Databse", Marker))),
            SpoConfigurationException.UnknownKey);

        Assert.Equal("Spo:Databse", error.Key);
        Assert.Contains("Spo:Databse", error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Spo:LockWait:Seconds")]
    [InlineData("Spo:Options:Pool:Size")]
    public void ANestedKeyWhereAValueBelongsIsUnknown(string key) =>
        Assert.Equal(key, Fails(() => Build(Config(("Spo:Database", "sqlite"), ("Spo:ConnectionString", "Data Source=:memory:"), (key, "1"))),
            SpoConfigurationException.UnknownKey).Key);

    [Fact]
    public void AnUnknownDatabaseNamesTheSettingAndListsTheRegisteredKeys()
    {
        var error = Assert.Throws<SpoModelException>(() => Build(Config(("Spo:Database", Marker), ("Spo:ConnectionString", "Data Source=:memory:"))));

        Assert.Equal(SpoModelException.UnknownProviderKey, error.Code);
        Assert.Contains("Spo:Database", error.Message, StringComparison.Ordinal);
        Assert.Contains("sqlite", error.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(Marker, error.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void AMissingDatabaseNamesTheSettingWhenNoProviderIsSuppliedInCode()
    {
        var error = Assert.Throws<ArgumentException>(() => Build(Config(("Spo:ConnectionString", Marker))));

        Assert.Contains("Spo:Database", error.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(Marker, error.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void AnUnknownKeyUnderOptionsIsTheProvidersError()
    {
        var error = Assert.Throws<SpoModelException>(() =>
            Build(Config(("Spo:Database", "sqlite"), ("Spo:ConnectionString", "Data Source=:memory:"), ("Spo:Options:Cache", Marker))));

        Assert.Equal(SpoModelException.ProviderSettingInvalid, error.Code);
        Assert.Contains("'Cache'", error.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(Marker, error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ANamedLayersSectionInsideSpoIsNotAnUnknownKey()
    {
        var configuration = Config(("Spo:Database", "sqlite"), ("Spo:ConnectionString", "Data Source=:memory:"),
            ("Spo:Archive:Database", "sqlite"), ("Spo:Archive:ConnectionString", "Data Source=:memory:"),
            ("Spo:Reports:Database", "sqlite"), ("Spo:Reports:ConnectionString", "Data Source=:memory:"));

        var layers = Build(configuration, services => services
            .AddSpo("archive", HostingModel.Definition(), configuration)
            .AddSpo("reports", HostingModel.Definition(), configuration, "SPO:REPORTS"));

        Assert.Equal(["archive", "reports"], layers);
    }

    [Fact]
    public void ASectionOfALayerThatIsNotRegisteredIsAnUnknownKey()
    {
        var error = Fails(() => Build(Config(("Spo:Database", "sqlite"), ("Spo:ConnectionString", "Data Source=:memory:"), ("Spo:Archive:Database", "sqlite"))),
            SpoConfigurationException.UnknownKey);

        Assert.Equal("Spo:Archive", error.Key);
    }

    private static string KeyText(byte fill, int length = 32) => Convert.ToBase64String(Enumerable.Repeat(fill, length).ToArray());

    [Fact]
    public void MaxPageSizeIsReadInAnyCase() => Assert.Equal(250, Read(Config(("SPO:maxPAGEsize", "250"))).MaxPageSize);

    [Theory]
    [InlineData("0")]
    [InlineData("-5")]
    [InlineData("ten")]
    [InlineData("1.5")]
    public void AMaxPageSizeThatIsNotAPositiveWholeNumberIsAValueError(string text) =>
        Assert.Equal("Spo:MaxPageSize", Fails(() => Read(Config(("Spo:MaxPageSize", text))), SpoConfigurationException.ValueInvalid).Key);

    [Fact]
    public void CursorKeysAreAListOfBase64KeysTheFirstSignsAndASecondOneRotates()
    {
        var options = Read(Config(("Spo:Cursor:Keys:0", KeyText(1)), ("Spo:cursor:KEYS:1", KeyText(2, 64))));

        Assert.NotNull(options.DataLayer);
        // The keys reach the layer: two keys, so a ring that holds the new key first and the old one still verifies is accepted at startup.
        Build(Config(("Spo:Database", "sqlite"), ("Spo:ConnectionString", "Data Source=:memory:"), ("Spo:Cursor:Keys:0", KeyText(1)), ("Spo:Cursor:Keys:1", KeyText(2))));
    }

    [Theory]
    [InlineData("not base64 at all!")]
    [InlineData("AAAA")] // 3 bytes: too short
    public void AKeyThatIsNotBase64OrTooShortIsAValueErrorThatNeverShowsIt(string key)
    {
        var error = Fails(() => Read(Config(("Spo:Cursor:Keys:0", key))), SpoConfigurationException.ValueInvalid);

        Assert.True(error.Key is "Spo:Cursor:Keys" or "Spo:Cursor:Keys:0");
        Assert.DoesNotContain(key, error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void TwoEqualKeysAndMoreThanEightKeysAreAValueError()
    {
        Fails(() => Read(Config(("Spo:Cursor:Keys:0", KeyText(1)), ("Spo:Cursor:Keys:1", KeyText(1)))), SpoConfigurationException.ValueInvalid);
        Fails(() => Read(Config(Enumerable.Range(0, 9).Select(i => ($"Spo:Cursor:Keys:{i}", (string?)KeyText((byte)(i + 1)))).ToArray())), SpoConfigurationException.ValueInvalid);
    }

    // Card P1.F16.3c: the section Keys chooses where the tenants' root keys come from.
    [Fact]
    public void RootKeysFromConfigurationAreReadAtEveryUseSoAReloadIsFollowed()
    {
        var tenant = new Guid("aaaaaaaa-0000-0000-0000-00000000000a");
        var configuration = Config(("Spo:keys:ROOT", KeyText(1)), ("Spo:Keys:Tenants:" + tenant.ToString("D").ToUpperInvariant(), KeyText(2)));
        var provider = Read(configuration).DataLayer.TenantKeyProvider!;

        Assert.Equal(Enumerable.Repeat((byte)1, 32), provider.GetRootKey(Guid.Empty));
        Assert.Equal(Enumerable.Repeat((byte)2, 32), provider.GetRootKey(tenant));
        Assert.Null(provider.GetRootKey(Guid.CreateVersion7()));
        configuration["Spo:Keys:Root"] = KeyText(3);
        Assert.Equal(Enumerable.Repeat((byte)3, 32), provider.GetRootKey(Guid.Empty));
        // A text that is no key of 32 bytes is no key.
        configuration["Spo:Keys:Root"] = KeyText(3, 16);
        Assert.Null(provider.GetRootKey(Guid.Empty));
        Build(Config(("Spo:Database", "sqlite"), ("Spo:ConnectionString", "Data Source=:memory:"), ("Spo:Keys:Provider", "Configuration"), ("Spo:Keys:Root", KeyText(1))));
    }

    [Fact]
    public void TheDatabaseProviderTakesAnOptionalServerKeyThatIsNeverShown()
    {
        var wrapped = Read(Config(("Spo:Keys:Provider", "database"), ("Spo:Keys:ServerKey", KeyText(9)))).DataLayer.TenantKeyProvider;
        var plain = Read(Config(("Spo:Keys:Provider", "Database"))).DataLayer.TenantKeyProvider;

        Assert.Equal(Enumerable.Repeat((byte)9, 32), Assert.IsType<SpoTenantKeys.DatabaseTenantKeyProvider>(wrapped).ServerKey);
        Assert.Null(Assert.IsType<SpoTenantKeys.DatabaseTenantKeyProvider>(plain).ServerKey);
        Build(Config(("Spo:Database", "sqlite"), ("Spo:ConnectionString", "Data Source=:memory:"), ("Spo:Keys:Provider", "Database"), ("Spo:Keys:ServerKey", KeyText(9))));

        foreach (var key in new[] { "not base64 at all!", KeyText(9, 16), KeyText(9, 33) })
        {
            var error = Fails(() => Read(Config(("Spo:Keys:Provider", "Database"), ("Spo:Keys:ServerKey", key))), SpoConfigurationException.ValueInvalid);
            Assert.Equal("Spo:Keys:ServerKey", error.Key);
            Assert.DoesNotContain(key, error.Message, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void ABadProviderOrAKeyThatBelongsToAnotherProviderFailsStartupNamingIt()
    {
        var lead = new[] { ("Spo:Database", (string?)"sqlite"), ("Spo:ConnectionString", "Data Source=:memory:") };
        Assert.Equal("Spo:Keys:Provider", Fails(() => Read(Config(("Spo:Keys:Provider", Marker))), SpoConfigurationException.ValueInvalid).Key);
        Assert.Equal("Spo:Keys", Fails(() => Read(Config(("Spo:Keys", Marker))), SpoConfigurationException.ValueInvalid).Key);
        Assert.Equal("Spo:Keys:ServerKey", Fails(() => Read(Config(("Spo:Keys:ServerKey", KeyText(1)))), SpoConfigurationException.UnknownKey).Key);
        Assert.Equal("Spo:Keys:Root", Fails(() => Read(Config(("Spo:Keys:Provider", "Database"), ("Spo:Keys:Root", KeyText(1)))), SpoConfigurationException.UnknownKey).Key);
        Assert.Equal("Spo:Keys:Rot", Fails(() => Build(Config([.. lead, ("Spo:Keys:Rot", KeyText(1))])), SpoConfigurationException.UnknownKey).Key);
        Assert.Equal("Spo:Keys:Tenants:x:y", Fails(() => Build(Config([.. lead, ("Spo:Keys:Tenants:x:y", KeyText(1))])), SpoConfigurationException.UnknownKey).Key);
        Assert.Equal("Spo:Keys:Root:Value", Fails(() => Build(Config([.. lead, ("Spo:Keys:Root:Value", KeyText(1))])), SpoConfigurationException.UnknownKey).Key);
    }

    [Fact]
    public void ATypoUnderCursorFailsStartupNamingIt()
    {
        var lead = new[] { ("Spo:Database", (string?)"sqlite"), ("Spo:ConnectionString", "Data Source=:memory:") };
        Assert.Equal("Spo:Cursor:Key", Fails(() => Build(Config([.. lead, ("Spo:Cursor:Key", KeyText(1))])), SpoConfigurationException.UnknownKey).Key);
        Assert.Equal("Spo:Curser", Fails(() => Build(Config([.. lead, ("Spo:Curser:Keys:0", KeyText(1))])), SpoConfigurationException.UnknownKey).Key);
        Assert.Equal("Spo:Cursor:Keys:0:Value", Fails(() => Build(Config([.. lead, ("Spo:Cursor:Keys:0:Value", KeyText(1))])), SpoConfigurationException.UnknownKey).Key);
        Assert.Equal("Spo:MaxPageSise", Fails(() => Build(Config([.. lead, ("Spo:MaxPageSise", "10")])), SpoConfigurationException.UnknownKey).Key);
    }
}
