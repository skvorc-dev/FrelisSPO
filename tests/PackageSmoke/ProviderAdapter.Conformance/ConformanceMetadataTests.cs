using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Tests.Conformance;
using Xunit;
using static Frelis.SPO.Abstractions.Providers.SpoCapability;

namespace ProviderAdapter.Conformance;

public sealed class ConformanceMetadataTests
{
    [Fact]
    public void ReadmeShowsTheCompiledFixture()
    {
        var readme = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "ConformancePackageReadme.md"));
        var typeName = nameof(ContractObjectSpaceTests);
        var fixtureName = nameof(ContractFixture);
        var expected = $"public sealed class {typeName}({fixtureName} fixture)\n"
            + $"    : {nameof(ObjectSpaceTests)}(fixture), {nameof(IClassFixture<>)}<{fixtureName}>, "
            + $"{nameof(IClassFixture<>)}<{nameof(AuxiliaryFixture)}>;";
        Assert.Contains(expected, readme.ReplaceLineEndings("\n"), StringComparison.Ordinal);
    }

    [Fact]
    public void EveryPackagedSuiteDeclaresItsProviderCapabilities()
    {
        var suites = typeof(ConformanceTests).Assembly.GetTypes().Where(type => type.IsAbstract && type.IsSubclassOf(typeof(ConformanceTests)));
        Assert.NotEmpty(suites);
        foreach (var suite in suites)
        {
            var capabilities = ConformanceRequirements.ForSuite(suite);
            Assert.Contains(AtomicSaveChanges, capabilities);
            Assert.Equal(capabilities.Distinct(), capabilities);
        }
    }
}

public sealed class LocklessGetForUpdateTests(LocklessFixture fixture) : GetForUpdateTests(fixture), IClassFixture<LocklessFixture>;

public sealed class LocklessHookLockTests(LocklessFixture fixture) : HookLockTests(fixture), IClassFixture<LocklessFixture>;

public sealed class LocklessRowLockTests(LocklessFixture fixture) : RowLockTests(fixture), IClassFixture<LocklessFixture>
{
    protected override bool IsProviderLockError(Exception exception) => throw new NotSupportedException();
    protected override string LockWaitQuery => throw new NotSupportedException();
    protected override string SetSessionLockWait(int milliseconds) => throw new NotSupportedException();
    protected override long LockWaitOf(ISpoObjectSpace space) => throw new NotSupportedException();
}

public sealed class LocklessSequentialLockTests(LocklessFixture fixture) : SequentialLockTests(fixture), IClassFixture<LocklessFixture>;

[ConformanceProviderCapabilities(AtomicSaveChanges, Savepoints, TransactionIsolation)]
public sealed class LocklessFixture : ProviderFixture
{
    public override ProviderDatabase CreateDatabase() => throw new InvalidOperationException("Row-lock tests must be skipped before a database opens.");
}
