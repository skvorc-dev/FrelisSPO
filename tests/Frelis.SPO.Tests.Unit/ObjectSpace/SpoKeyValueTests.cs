using System.Globalization;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Core.ObjectSpace;
using Xunit;

namespace Frelis.SPO.Tests.Unit.ObjectSpace;

public sealed class SpoKeyValueTests
{
    [Fact]
    public void ScalarKeysRoundTripAsInvariantText()
    {
        SpoKeyValue[] keys = [Guid.Empty, Guid.Parse("daeb9f10-c415-47ba-b06f-ca83d405a4f5"), " (a, b) ", "", int.MinValue, long.MaxValue];
        foreach (var key in keys)
            Assert.Equal(key, SpoKeyValue.FromKeyText(key.ToKeyText(), key.Values[0].GetType()));
        Assert.Equal("(-2147483648)", ((SpoKeyValue)int.MinValue).ToString());
    }

    [Fact]
    public void KeyTextDoesNotFollowTheCurrentCulture()
    {
        var previous = CultureInfo.CurrentCulture;
        try
        {
            var culture = (CultureInfo)CultureInfo.InvariantCulture.Clone();
            culture.NumberFormat.NegativeSign = "\u2212";
            CultureInfo.CurrentCulture = culture;
            Assert.Equal("(-5)", ((SpoKeyValue)(-5)).ToString());
            Assert.Equal("(-5, -6)", new SpoKeyValue(-5, -6L).ToString());
        }
        finally
        {
            CultureInfo.CurrentCulture = previous;
        }
    }

    [Fact]
    public void UnsupportedKeyTextFailsWithoutEchoingTheInput()
    {
        Assert.Equal("SPO1505", Assert.Throws<Frelis.SPO.Abstractions.Exceptions.SpoKeyTextException>(() =>
            new SpoKeyValue(1, "private").ToKeyText()).Code);
        Assert.Throws<Frelis.SPO.Abstractions.Exceptions.SpoKeyTextException>(() => new SpoKeyValue((object)1.25m).ToKeyText());
        var invalid = Assert.Throws<Frelis.SPO.Abstractions.Exceptions.SpoKeyTextException>(() => SpoKeyValue.FromKeyText("private", typeof(long)));
        Assert.DoesNotContain("private", invalid.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void KeysWithEqualValuesInTheSameOrderAreEqualWithTheSameHash()
    {
        var id = Guid.CreateVersion7();
        var a = new SpoKeyValue(id, 7L, "x");
        var b = new SpoKeyValue(id, 7L, "x");
        Assert.True(a.Equals(b));
        Assert.True(a == b);
        Assert.False(a != b);
        Assert.Equal(a.GetHashCode(), b.GetHashCode());
        Assert.Equal(3, a.Count);
        Assert.Equal([id, 7L, "x"], a.Values);
    }

    [Fact]
    public void OrderCountAndClrTypeOfValuesMatter()
    {
        Assert.NotEqual(new SpoKeyValue(1L, 2L), new SpoKeyValue(2L, 1L));
        Assert.NotEqual(new SpoKeyValue(1L), new SpoKeyValue(1L, 2L));
        Assert.NotEqual(new SpoKeyValue(1L), new SpoKeyValue(1)); // a long and an int are different keys, as in a typed column
        Assert.False(new SpoKeyValue(1L).Equals(null));
        Assert.False(new SpoKeyValue(1L) == null);
        Assert.True((SpoKeyValue?)null == null);
    }

    [Fact]
    public void GuidConvertsToASingleValueKey()
    {
        var id = Guid.CreateVersion7();
        SpoKeyValue key = id;
        Assert.Equal(id, Assert.Single(key.Values));
        Assert.Equal(key, SpoKeyValue.FromGuid(id));
        Assert.True(key == id);
    }

    [Fact]
    public void SingleValueKeyEqualityAndHashMatchSpanConstructorForAllKeyTypes()
    {
        var guid = Guid.CreateVersion7();
        SpoKeyValue guidImplicit = guid;
        var guidSpan = new SpoKeyValue([guid]);
        Assert.Equal(guidSpan, guidImplicit);
        Assert.Equal(guidSpan.GetHashCode(), guidImplicit.GetHashCode());
        Assert.Equal($"({guid})", guidImplicit.ToString());

        SpoKeyValue intImplicit = 42;
        var intSpan = new SpoKeyValue([42]);
        Assert.Equal(intSpan, intImplicit);
        Assert.Equal(intSpan.GetHashCode(), intImplicit.GetHashCode());
        Assert.Equal("(42)", intImplicit.ToString());

        SpoKeyValue longImplicit = 42L;
        var longSpan = new SpoKeyValue([42L]);
        Assert.Equal(longSpan, longImplicit);
        Assert.Equal(longSpan.GetHashCode(), longImplicit.GetHashCode());
        Assert.Equal("(42)", longImplicit.ToString());
        Assert.NotEqual(intImplicit, longImplicit);

        SpoKeyValue stringImplicit = "alpha";
        var stringSpan = new SpoKeyValue(["alpha"]);
        Assert.Equal(stringSpan, stringImplicit);
        Assert.Equal(stringSpan.GetHashCode(), stringImplicit.GetHashCode());
        Assert.Equal("(alpha)", stringImplicit.ToString());
    }

    [Fact]
    public void KeyWithoutValuesOrWithNullOrArrayValueIsRejected()
    {
        Assert.Throws<ArgumentException>(() => new SpoKeyValue());
        Assert.Throws<ArgumentException>(() => new SpoKeyValue(1L, null!));
        Assert.Throws<ArgumentException>(() => new SpoKeyValue(new byte[] { 1 }));
    }

    [Fact]
    public void ValuesAreCopiedAndCannotBeChanged()
    {
        var values = new object[] { 1L, 2L };
        var key = new SpoKeyValue(values);
        values[0] = 9L;
        Assert.Equal(1L, key.Values[0]);
        Assert.Throws<NotSupportedException>(() => ((IList<object>)key.Values)[0] = 9L);
    }

    [Fact]
    public void InvalidKeyMessageIsLocalized()
    {
        var previous = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentUICulture = new CultureInfo("de");
            Assert.Contains("Schlüssel", Assert.Throws<ArgumentException>(() => new SpoKeyValue()).Message);
            CultureInfo.CurrentUICulture = new CultureInfo("hr");
            Assert.Contains("Ključ", Assert.Throws<ArgumentException>(() => new SpoKeyValue()).Message);
            CultureInfo.CurrentUICulture = new CultureInfo("es");
            Assert.Contains("clave", Assert.Throws<ArgumentException>(() => new SpoKeyValue()).Message);
        }
        finally
        {
            CultureInfo.CurrentUICulture = previous;
        }
    }

    [Fact]
    public void ChangeSummaryOfAGuidKeyCarriesTheKey()
    {
        var id = Guid.CreateVersion7();
        var summary = new SpoChangeSummary("App.Person", id, SpoChangeOperation.Added);
        Assert.Equal(SpoKeyValue.FromGuid(id), summary.Key);
        Assert.Equal(summary, SpoChangeSummary.Of("App.Person", id, SpoChangeOperation.Added));

        var composite = SpoChangeSummary.Of("App.Line", new SpoKeyValue(1L, 2L), SpoChangeOperation.Updated);
        Assert.Equal(Guid.Empty, composite.Id);
        Assert.Equal(new SpoKeyValue(1L, 2L), composite.Key);
    }
}
