using Frelis.SPO.MiddleTier.Client;
using Xunit;

namespace Frelis.SPO.Tests.MiddleTier.Client;

public sealed class RemoteCacheKeyTests
{
    [Theory]
    [InlineData("sample-token")]
    [InlineData("sample-\u00e9-\u7cbe")]
    [InlineData(null)]
    public void TheDigestAndOwnedCompanyOrderIdentifyTheEntry(string? token)
    {
        var first = Guid.NewGuid();
        var second = Guid.NewGuid();
        Guid[] selection = [first, second];
        var key = RemoteCacheKey.Create(token, selection);
        Assert.True(key.Matches(RemoteCacheKey.Hash(token), selection));
        Assert.False(key.Matches(RemoteCacheKey.Hash("other"), selection));
        Assert.False(key.Matches(RemoteCacheKey.Hash(token), [second, first]));
        Assert.False(key.Matches(RemoteCacheKey.Hash(token), [first]));
        selection[0] = second;
        Assert.False(key.Matches(RemoteCacheKey.Hash(token), selection));
        Assert.True(key.Matches(RemoteCacheKey.Hash(token), [first, second]));
    }

    [Fact]
    public void LargeUtf8TokensUseTheSameDigestAndNullMeansAnEmptyToken()
    {
        var token = new string('\u00e9', 4096);
        var key = RemoteCacheKey.Create(token, []);
        Assert.True(key.Matches(RemoteCacheKey.Hash(token), []));
        Assert.False(key.Matches(RemoteCacheKey.Hash(token + "a"), []));
        Assert.Equal(RemoteCacheKey.Hash(null), RemoteCacheKey.Hash(string.Empty));
    }
}
