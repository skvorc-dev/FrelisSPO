using Frelis.SPO.Abstractions.Query;
using Xunit;

namespace Frelis.SPO.Tests.Unit;

public sealed class RawSqlOptionsTests
{
    [Fact]
    public void ReadAndWriteTableDeclarationsAreReadOnlySnapshots()
    {
        var tables = new[] { typeof(int), typeof(string) };
        var read = new SpoSqlOptions { Tables = tables };
        var write = new SpoSqlWriteOptions { Tables = tables };
        tables[0] = typeof(decimal);

        foreach (var snapshot in new[] { read.Tables, write.Tables })
        {
            Assert.Equal([typeof(int), typeof(string)], snapshot);
            var view = Assert.IsAssignableFrom<IList<Type>>(snapshot);
            Assert.Throws<NotSupportedException>(() => view[0] = typeof(decimal));
        }
        Assert.Null(new SpoSqlOptions().Tables);
        Assert.Null(new SpoSqlWriteOptions().Tables);
    }
}
