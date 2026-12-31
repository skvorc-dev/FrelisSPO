using System.Globalization;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Core.Query;
using Frelis.SPO.Core.Remote;
using Frelis.SPO.Tests.Unit.Query;
using Xunit;

namespace Frelis.SPO.Tests.Unit;

public sealed class ParserRoundTripTests
{
    [Theory]
    [InlineData(20261230)]
    [InlineData(731)]
    public void SeededOrdinaryValuesRoundTripAndIncompleteFormatsGiveTypedErrors(int seed)
    {
        var random = new Random(seed);
        var rowType = SpoWireJsonContext.Default.SpoRemoteRow;
        for (var index = 0; index < 16; index++)
        {
            var value = random.Next(-10_000, 10_001);
            var text = value.ToString(CultureInfo.InvariantCulture);

            var filter = SpoFilter.Parse<FpItem>($"(Rank eq {text})");
            Assert.Equal(SpoFilter.FromLambda<FpItem>(item => item.Rank == value), filter);
            Assert.Equal(filter, SpoFilter.FromJson<FpItem>(filter.ToJson()));
            FilterParserTests.Fails(() => SpoFilter.Parse<FpItem>($"(Rank eq {text}"), SpoFilterSyntaxError.UnexpectedToken);

            var row = new SpoRemoteRow { Key = SpoWireValue.From(value), Fields = [] };
            var wire = SpoWireJson.Write(row, rowType);
            Assert.Equal(wire, SpoWireJson.Write(SpoWireJson.Read(wire, rowType), rowType));
            var wireError = Assert.Throws<SpoWireException>(() => SpoWireJson.Read(wire.AsSpan(0, wire.Length - 1), rowType));
            Assert.Equal("SPO1200", wireError.Code);

            SpoKeyValue key = value;
            Assert.Equal(key, SpoKeyValue.FromKeyText(key.ToKeyText(), typeof(int)));
            var keyError = Assert.Throws<SpoKeyTextException>(() => SpoKeyValue.FromKeyText(text + ".", typeof(int)));
            Assert.Equal("SPO1505", keyError.Code);
        }
    }
}
