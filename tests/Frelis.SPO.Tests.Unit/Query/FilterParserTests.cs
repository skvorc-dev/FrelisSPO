using System.Linq.Expressions;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Query;
using Xunit;

namespace Frelis.SPO.Tests.Unit.Query;

public enum FpLevel
{
    Low,
    High,
}

public enum FpWide : long
{
    None = 0,
    Huge = 5_000_000_000,
}

[SpoEntity("6a3e1c70-41d2-4b8e-9f1a-2c3d4e5f6071")]
public partial class FpCustomer : SPOLiteObject<Guid>
{
    [SpoField(1)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";

    [SpoAssociation("FpItem-Customer")] public partial SpoCollection<FpItem> Items { get; }
}

[SpoEntity("6a3e1c70-41d2-4b8e-9f1a-2c3d4e5f6072")]
public partial class FpItem : SPOBaseObject
{
    [SpoField(1)] public string Title { get => field; set => SetPropertyValue(nameof(Title), ref field, value); } = "";
    [SpoField(2)] public string? Note { get => field; set => SetPropertyValue(nameof(Note), ref field, value); }
    [SpoField(3)] public int Rank { get => field; set => SetPropertyValue(nameof(Rank), ref field, value); }
    [SpoField(4)] public long? Size { get => field; set => SetPropertyValue(nameof(Size), ref field, value); }
    [SpoField(7), SpoPrecision(18, 2)] public decimal Amount { get => field; set => SetPropertyValue(nameof(Amount), ref field, value); }
    [SpoField(8)] public double Ratio { get => field; set => SetPropertyValue(nameof(Ratio), ref field, value); }
    [SpoField(10)] public DateTime? Due { get => field; set => SetPropertyValue(nameof(Due), ref field, value); }
    [SpoField(11)] public DateTimeOffset Stamp { get => field; set => SetPropertyValue(nameof(Stamp), ref field, value); }
    [SpoField(12)] public DateOnly Day { get => field; set => SetPropertyValue(nameof(Day), ref field, value); }
    [SpoField(13)] public TimeOnly Time { get => field; set => SetPropertyValue(nameof(Time), ref field, value); }
    [SpoField(15)] public Guid Code { get => field; set => SetPropertyValue(nameof(Code), ref field, value); }
    [SpoField(16)] public Guid? Branch { get => field; set => SetPropertyValue(nameof(Branch), ref field, value); }
    [SpoField(17)] public FpLevel Level { get => field; set => SetPropertyValue(nameof(Level), ref field, value); }
    [SpoField(18), SpoEnumFormat(SpoEnumFormat.TextPascalCase)] public FpLevel Stage { get => field; set => SetPropertyValue(nameof(Stage), ref field, value); }
    [SpoField(19)] public bool Active { get => field; set => SetPropertyValue(nameof(Active), ref field, value); }
    [SpoField(20)] public byte[]? Data { get => field; set => SetPropertyValue(nameof(Data), ref field, value); }
    [SpoField(21), SpoAssociation("FpItem-Customer")] public partial FpCustomer? Customer { get; set; }
    [SpoField(22)] public FpWide Wide { get => field; set => SetPropertyValue(nameof(Wide), ref field, value); }
    [SpoField(23)] public FpLevel? Maybe { get => field; set => SetPropertyValue(nameof(Maybe), ref field, value); }
    [SpoField(24)] public string In { get => field; set => SetPropertyValue(nameof(In), ref field, value); } = "";

    [SpoAssociation("FpChild-Parent")] public partial SpoCollection<FpChild> Children { get; }

    public string Display => Title + "!";
}

[SpoEntity("6a3e1c70-41d2-4b8e-9f1a-2c3d4e5f6073")]
public partial class FpChild : SPOLiteObject<int>
{
    [SpoField(1), SpoAssociation("FpChild-Parent")] public partial FpItem? Parent { get; set; }
}

/// <summary>
/// The text filter grammar (card P1.F18.5): each form builds the tree the equivalent lambda builds; literal typing, arguments, the
/// parser limits and the typed errors with position and token kind.
/// </summary>
public sealed class FilterParserTests
{
    internal static readonly Guid Key = new("0199c000-0000-7000-8000-000000000001");
    internal static readonly Guid Other = new("0199c000-0000-7000-8000-000000000002");
    private static readonly DateTime Noon = new(2026, 11, 17, 12, 0, 0, DateTimeKind.Utc);

    private static SpoFilter L(Expression<Func<FpItem, bool>> lambda) => SpoFilter.FromLambda(lambda);

    private static SpoFilter P(string text, params object?[] args) => SpoFilter.Parse<FpItem>(text, args);

    internal static SpoFilterSyntaxException Fails(Action action, SpoFilterSyntaxError reason)
    {
        var ex = Assert.Throws<SpoFilterSyntaxException>(action);
        Assert.Equal(reason, ex.Reason);
        Assert.Equal("SPO1230", ex.Code);
        return ex;
    }

    private static SpoFilterSyntaxException Fails(string text, SpoFilterSyntaxError reason, params object?[] args) =>
        Fails(() => P(text, args), reason);

    [Fact]
    public void ComparisonsBuildTheTreeOfTheLambda()
    {
        Assert.Equal(L(x => x.Rank == 3), P("Rank eq 3"));
        Assert.Equal(L(x => x.Rank != 3), P("Rank ne 3"));
        Assert.Equal(L(x => x.Rank > 3), P("Rank gt 3"));
        Assert.Equal(L(x => x.Rank >= 3), P("Rank ge 3"));
        Assert.Equal(L(x => x.Rank < 3), P("Rank lt 3"));
        Assert.Equal(L(x => x.Rank <= -3), P("Rank le -3"));
        Assert.Equal(L(x => x.Title == "a" && x.Note != "b"), P("Title eq 'a' and Note ne 'b'"));
        Assert.Equal(L(x => x.Active), P("Active eq true"));
        Assert.Equal(L(x => x.Active == false), P("Active eq false"));
    }

    [Fact]
    public void KeywordsAreCaseInsensitiveAndNamesAreExact()
    {
        Assert.Equal(L(x => x.Rank == 3 && x.Note == null), P("Rank EQ 3 AND Note Eq NULL"));
        Fails("rank eq 3", SpoFilterSyntaxError.UnknownName);
        Fails("RANK eq 3", SpoFilterSyntaxError.UnknownName);
        // A non-ASCII letter whose upper case is ASCII does not make a keyword.
        Fails("Rank eq 3 аnd Rank eq 4", SpoFilterSyntaxError.UnexpectedToken);
    }

    [Fact]
    public void AndBindsTighterThanOrAndBothGroupToTheLeftLikeCSharp()
    {
        Assert.Equal(L(x => x.Rank == 1 || x.Rank == 2 && x.Rank == 3), P("Rank eq 1 or Rank eq 2 and Rank eq 3"));
        Assert.Equal(L(x => x.Rank == 1 && x.Rank == 2 && x.Rank == 3), P("Rank eq 1 and Rank eq 2 and Rank eq 3"));
        Assert.Equal(L(x => (x.Rank == 1 || x.Rank == 2) && x.Rank == 3), P("(Rank eq 1 or Rank eq 2) and Rank eq 3"));
        Assert.Equal(L(x => !(x.Active && x.Rank == 1) || !x.Active), P("not (Active eq true and Rank eq 1) or not Active eq true"));
        Assert.Equal(L(x => !!(x.Rank == 1)), P("not not Rank eq 1"));
    }

    [Fact]
    public void NullTakesEqAndNeOnly()
    {
        Assert.Equal(L(x => x.Note == null), P("Note eq null"));
        Assert.Equal(L(x => x.Size != null), P("Size ne null"));
        Assert.Equal(L(x => x.Customer == null), P("Customer eq null"));
        var ex = Fails("Size gt null", SpoFilterSyntaxError.OperatorNotAllowed);
        Assert.Equal(5, ex.Position);
        Assert.Equal(SpoFilterTokenKind.Keyword, ex.TokenKind);
    }

    [Fact]
    public void TextMatchesAreOrdinalAndOnTextOnly()
    {
        Assert.Equal(L(x => x.Title.Contains("a")), P("Title contains 'a'"));
        Assert.Equal(L(x => x.Title.StartsWith("a", StringComparison.Ordinal)), P("Title startswith 'a'"));
        Assert.Equal(L(x => x.Title.EndsWith("a", StringComparison.Ordinal)), P("Title endswith 'a'"));
        Assert.Equal(L(x => !x.Note!.Contains("%_")), P("not Note contains '%_'"));
        Fails("Rank contains '1'", SpoFilterSyntaxError.OperatorNotAllowed);
        Fails("Stage contains 'H'", SpoFilterSyntaxError.OperatorNotAllowed);
        Fails("Title contains null", SpoFilterSyntaxError.InvalidLiteral);
        Fails("Title contains 5", SpoFilterSyntaxError.InvalidLiteral);
    }

    [Fact]
    public void InBuildsTheSetOfTheLambdaWithNullAsAnExtraCheck()
    {
        List<Guid?> branches = [Key, null];
        Guid[] codes = [Other, Key];
        Guid[] one = [Key];
        string[] titles = ["b", "a"];
        int[] ranks = [3, 1];
        Assert.Equal(L(x => codes.Contains(x.Code)), P($"Code in ('{Key}', '{Other}', '{Key}')"));
        Assert.Equal(L(x => titles.Contains(x.Title)), P("Title in ('a', 'b')"));
        Assert.Equal(L(x => ranks.Contains(x.Rank)), P("Rank in (1, 3)"));
        Assert.Equal(L(x => branches.Contains(x.Branch)), P($"Branch in ('{Key}', null)"));
        Assert.Equal(L(x => one.Contains(x.Customer!.Id)), P($"Customer.Id in ('{Key}')"));
        FpLevel[] levels = [FpLevel.Low];
        double[] ratios = [1.5];
        Assert.Equal(L(x => levels.Contains(x.Level)), P("Level in ('Low')"));
        Assert.Equal(L(x => ratios.Contains(x.Ratio)), P("Ratio in (1.5)"));
        Fails("Data in ('AQ==')", SpoFilterSyntaxError.OperatorNotAllowed);
        Fails($"Customer in ('{Key}')", SpoFilterSyntaxError.OperatorNotAllowed);
        Fails("Rank in ()", SpoFilterSyntaxError.UnexpectedToken);
        Fails("Rank in (1 2)", SpoFilterSyntaxError.UnexpectedToken);
    }

    [Fact]
    public void ReferencesCompareByTheirStoredKey()
    {
        Assert.Equal(L(x => x.Customer!.Id == Key), P($"Customer.Id eq '{Key}'"));
        Assert.Equal(L(x => x.Customer!.Id == Key), P($"Customer eq '{Key}'"));
        Assert.Equal(L(x => x.Customer != null), P("Customer ne null"));
        Fails($"Customer gt '{Key}'", SpoFilterSyntaxError.OperatorNotAllowed);
        // Card P1.F18.2: a field of the referenced object is a reference path.
        Assert.Equal(L(x => x.Customer!.Name == "a"), P("Customer.Name eq 'a'"));
        Assert.Equal(9, Fails("Customer.Nope eq 'a'", SpoFilterSyntaxError.UnknownName).Position);
        Assert.Equal(9, Fails("Customer.Items eq null", SpoFilterSyntaxError.CollectionPath).Position);
    }

    [Fact]
    public void EveryLiteralTypeIsTypedByItsField()
    {
        Assert.Equal(L(x => x.Size == 9_223_372_036_854_775_807), P("Size eq 9223372036854775807"));
        Assert.Equal(L(x => x.Amount == 12.34m), P("Amount eq 12.34"));
        Assert.Equal(L(x => x.Amount < -0.5m), P("Amount lt -0.50"));
        Assert.Equal(L(x => x.Ratio > 1.5e3), P("Ratio gt 1.5e3"));
        Assert.Equal(L(x => x.Due < Noon), P("Due lt '2026-11-17T12:00:00Z'"));
        Assert.Equal(L(x => x.Due < Noon.AddTicks(1234567)), P("Due lt '2026-11-17T12:00:00.1234567Z'"));
        Assert.Equal(L(x => x.Stamp == new DateTimeOffset(2026, 11, 17, 12, 0, 0, TimeSpan.FromHours(2))), P("Stamp eq '2026-11-17T12:00:00+02:00'"));
        Assert.Equal(L(x => x.Day >= new DateOnly(2026, 2, 28)), P("Day ge '2026-02-28'"));
        Assert.Equal(L(x => x.Time < new TimeOnly(8, 30)), P("Time lt '08:30'"));
        Assert.Equal(L(x => x.Time < new TimeOnly(8, 30, 15, 250)), P("Time lt '08:30:15.250'"));
        Assert.Equal(L(x => x.Code == Key), P($"Code eq '{Key}'"));
        Assert.Equal(L(x => x.Level == FpLevel.High), P("Level eq 'High'"));
        Assert.Equal(L(x => x.Level > FpLevel.Low), P("Level gt 'Low'"));
        Assert.Equal(L(x => x.Maybe == FpLevel.High), P("Maybe eq 'High'"));
        Assert.Equal(L(x => x.Wide == FpWide.Huge), P("Wide eq 'Huge'"));
        Assert.Equal(L(x => x.Stage == FpLevel.High), P("Stage eq 'High'"));
        Assert.Equal(L(x => x.Title == "it's"), P("Title eq 'it''s'"));
        Assert.Equal(L(x => x.Title == ""), P("Title eq ''"));
    }

    [Fact]
    public void LiteralsOutsideTheirFormOrRangeAreRefused()
    {
        long outsideRank = 2_147_483_648L;
        Assert.Equal(L(x => x.Rank == outsideRank), P("Rank eq 2147483648"));
        Assert.Equal(L(x => x.Size == 9_223_372_036_854_775_808m), P("Size eq 9223372036854775808"));
        Fails("Ratio eq 1e999", SpoFilterSyntaxError.LiteralOutOfRange);
        Assert.Equal(L(x => x.Rank == 1.5), P("Rank eq 1.5"));
        Assert.Equal(L(x => x.Rank > 3.5), P("Rank gt 35e-1"));
        Assert.Equal("SPO1013", Assert.Throws<SpoQueryNotSupportedException>(() => P("Rank eq 1e-100")).Code);
        var maximumDecimal = decimal.MaxValue;
        Assert.Equal(L(x => x.Rank < maximumDecimal), P("Rank lt 79228162514264337593543950335"));
        Assert.Equal("SPO1013", Assert.Throws<SpoQueryNotSupportedException>(() => P("Rank eq 7922816251426433759354395033.6")).Code);
        Fails("Rank eq '1'", SpoFilterSyntaxError.InvalidLiteral);
        // The declared scale is 2: at the scale it fits, above it is refused (also with trailing digits that change the value).
        Assert.Equal(L(x => x.Amount == 0.12m), P("Amount eq 0.12"));
        Assert.Equal(L(x => x.Amount == 0.1m), P("Amount eq 0.100"));
        Assert.Equal(10, Fails("Amount eq 0.123", SpoFilterSyntaxError.LiteralOutOfRange).Position);
        Fails("Amount eq 10000000000000000", SpoFilterSyntaxError.LiteralOutOfRange);
        // Times must be UTC with Z; Guid in the D form only; enums by exact name, never a number.
        Fails("Due lt '2026-11-17T12:00:00'", SpoFilterSyntaxError.InvalidLiteral);
        Fails("Due lt '2026-11-17T12:00:00+01:00'", SpoFilterSyntaxError.InvalidLiteral);
        Fails("Due lt '2026-11-17'", SpoFilterSyntaxError.InvalidLiteral);
        Fails("Day eq '17.11.2026'", SpoFilterSyntaxError.InvalidLiteral);
        Fails($"Code eq '{Key:N}'", SpoFilterSyntaxError.InvalidLiteral);
        Fails($"Code eq '{Key:B}'", SpoFilterSyntaxError.InvalidLiteral);
        Fails($"Code eq '{Key.ToString().ToUpperInvariant()}x'", SpoFilterSyntaxError.InvalidLiteral);
        Fails("Level eq 1", SpoFilterSyntaxError.InvalidLiteral);
        Fails("Level eq 'high'", SpoFilterSyntaxError.InvalidLiteral);
        Fails("Level eq '1'", SpoFilterSyntaxError.InvalidLiteral);
        Fails("Active eq 1", SpoFilterSyntaxError.InvalidLiteral);
        Fails("Active eq 'true'", SpoFilterSyntaxError.InvalidLiteral);
        Fails("Title eq true", SpoFilterSyntaxError.InvalidLiteral);
        Fails("Data eq 'AQID'", SpoFilterSyntaxError.InvalidLiteral);
    }

    [Fact]
    public void OrderComparisonsAreRefusedWhereTheTypeHasNoOrder()
    {
        Fails($"Code gt '{Key}'", SpoFilterSyntaxError.OperatorNotAllowed);
        Fails("Title lt 'b'", SpoFilterSyntaxError.OperatorNotAllowed);
        Fails("Active gt false", SpoFilterSyntaxError.OperatorNotAllowed);
        Fails("Stage gt 'Low'", SpoFilterSyntaxError.OperatorNotAllowed);
        Fails("Data ge null", SpoFilterSyntaxError.OperatorNotAllowed);
    }

    [Fact]
    public void ArgumentsAreTypedLikeLiteralsAndGiveTheSameTree()
    {
        byte[] bytes = [1, 2, 3];
        Assert.Equal(P("Title eq 'a'"), P("Title eq ?", "a"));
        Assert.Equal(P("Rank gt 3 and Size le 5"), P("Rank gt ? and Size le ?", 3, 5L));
        Assert.Equal(P("Amount ge 12.5"), P("Amount ge ?", 12.5m));
        Assert.Equal(P("Due lt '2026-11-17T12:00:00Z'"), P("Due lt ?", Noon));
        Assert.Equal(P("Due lt '2026-11-17T12:00:00Z'"), P("Due lt ?", Noon.ToLocalTime()));
        Assert.Equal(P("Day eq '2026-11-17'"), P("Day eq ?", new DateOnly(2026, 11, 17)));
        Assert.Equal(P($"Code eq '{Key}'"), P("Code eq ?", Key));
        Assert.Equal(P("Level eq 'High'"), P("Level eq ?", FpLevel.High));
        Assert.Equal(P("Active eq true"), P("Active eq ?", true));
        Assert.Equal(P("Note eq null"), P("Note eq ?", [null]));
        Assert.Equal(P($"Code in ('{Key}', '{Other}')"), P("Code in (?, ?)", Other, Key));
        Assert.Equal(P($"Customer.Id eq '{Key}'"), P("Customer.Id eq ?", Key));
        Assert.Equal(P("Title contains 'x'"), P("Title contains ?", "x"));
        Assert.Equal(L(x => x.Data == bytes), P("Data eq ?", bytes));
        // Called directly, the arguments are a list.
        Assert.Equal(P("Rank eq 5"), SpoFilter.Parse<FpItem>("Rank eq ?", [5]));
        Assert.Equal(P("Title eq 'a'"), SpoFilter.Parse<FpItem>("Title eq ?", ["a"]));
        // The filter keeps its own copy of an array argument.
        var copy = P("Data eq ?", bytes);
        bytes[0] = 9;
        Assert.NotEqual(L(x => x.Data == bytes), copy);
    }

    [Fact]
    public void AHostileArgumentStaysAValue()
    {
        const string hostile = "x' OR '1'='1'; DROP TABLE FpItem; --";
        var filter = P("Title eq ? and Note contains ?", hostile, hostile);
        Assert.Equal(L(x => x.Title == hostile && x.Note!.Contains(hostile)), filter);
        Assert.DoesNotContain("DROP", filter.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void WrongArgumentsAreTypedErrors()
    {
        Assert.Equal(21, Fails("Rank eq ? or Rank eq ?", SpoFilterSyntaxError.ArgumentCount, 1).Position);
        Assert.Equal(SpoFilterTokenKind.End, Fails("Rank eq ?", SpoFilterSyntaxError.ArgumentCount, 1, 2).TokenKind);
        Fails("Rank eq 1", SpoFilterSyntaxError.ArgumentCount, 1);
        Assert.Equal(P("Rank eq 1"), P("Rank eq ?", 1L));
        Assert.Equal(P("Rank ge 3.5"), P("Rank ge ?", 3.5));
        Fails("Rank eq ?", SpoFilterSyntaxError.ArgumentType, "1");
        Fails("Level eq ?", SpoFilterSyntaxError.ArgumentType, 1);
        Fails("Due eq ?", SpoFilterSyntaxError.ArgumentType, new DateTime(2026, 1, 1));
        Fails("Amount eq ?", SpoFilterSyntaxError.LiteralOutOfRange, 0.125m);
        Fails("Title contains ?", SpoFilterSyntaxError.ArgumentType, [null]);
        Fails("Title contains ?", SpoFilterSyntaxError.ArgumentType, 5);
    }

    [Fact]
    public void UnknownAndUnusableNamesGiveThePositionNotTheName()
    {
        var unknown = Fails("Rank eq 1 and Secret_Field eq 2", SpoFilterSyntaxError.UnknownName);
        Assert.Equal(14, unknown.Position);
        Assert.Equal(SpoFilterTokenKind.Name, unknown.TokenKind);
        Assert.DoesNotContain("Secret_Field", unknown.Message, StringComparison.Ordinal);
        Fails("Display eq 'a!'", SpoFilterSyntaxError.NotFilterable);
        Fails("Children eq null", SpoFilterSyntaxError.CollectionPath);
        Fails("Title.Length eq 1", SpoFilterSyntaxError.NotFilterable);
        // The key is a column although SPOObject<TKey> hides the attributed Id.
        Assert.Equal(new SpoFilterComparison("Id", SpoComparisonOperator.Equal, new SpoFilterLiteral(Key)), P($"Id eq '{Key}'").Root);
        // A field spelled like a keyword is a name where a condition starts.
        Assert.Equal(L(x => x.In == "a"), P("In eq 'a'"));
    }

    [Fact]
    public void SyntaxErrorsGiveThePositionAndTheTokenKind()
    {
        var function = Fails("length(Title) eq 1", SpoFilterSyntaxError.FunctionCall);
        Assert.Equal((0, SpoFilterTokenKind.Name), (function.Position, function.TokenKind));
        var op = Fails("Rank like 1", SpoFilterSyntaxError.UnknownOperator);
        Assert.Equal((5, SpoFilterTokenKind.Name), (op.Position, op.TokenKind));
        Assert.Equal(SpoFilterTokenKind.Keyword, Fails("Rank and 1", SpoFilterSyntaxError.UnknownOperator).TokenKind);
        var equals = Fails("Rank = 1", SpoFilterSyntaxError.UnexpectedToken);
        Assert.Equal((5, SpoFilterTokenKind.Character), (equals.Position, equals.TokenKind));
        Assert.Equal(SpoFilterTokenKind.End, Fails("Rank eq", SpoFilterSyntaxError.UnexpectedToken).TokenKind);
        Assert.Equal(SpoFilterTokenKind.End, Fails("(Rank eq 1", SpoFilterSyntaxError.UnexpectedToken).TokenKind);
        Assert.Equal(SpoFilterTokenKind.CloseParenthesis, Fails("Rank eq 1)", SpoFilterSyntaxError.UnexpectedToken).TokenKind);
        Assert.Equal(SpoFilterTokenKind.Name, Fails("Rank eq 1 Title eq 'a'", SpoFilterSyntaxError.UnexpectedToken).TokenKind);
        Assert.Equal(8, Fails("Rank eq 'open", SpoFilterSyntaxError.UnterminatedString).Position);
        Fails("Rank eq 5abc", SpoFilterSyntaxError.InvalidNumber);
        Fails("Rank eq 1.", SpoFilterSyntaxError.InvalidNumber);
        Fails("Rank eq 1.2.3", SpoFilterSyntaxError.InvalidNumber);
        Fails("Rank eq +1", SpoFilterSyntaxError.UnexpectedToken);
        Fails("Title eq \"a\"", SpoFilterSyntaxError.UnexpectedToken);
        Fails("Customer. eq null", SpoFilterSyntaxError.UnexpectedToken);
        Fails("", SpoFilterSyntaxError.Empty);
        Fails("   ", SpoFilterSyntaxError.Empty);
        Fails("Active", SpoFilterSyntaxError.UnexpectedToken);
        Fails("and Rank eq 1", SpoFilterSyntaxError.UnexpectedToken);
    }

    [Fact]
    public void TheInputLimitIsCheckedBeforeAnythingIsRead()
    {
        var text = "Rank eq 1".PadRight(4096);
        Assert.Equal(P("Rank eq 1"), P(text));
        var ex = Fails(text + "x", SpoFilterSyntaxError.InputTooLong);
        Assert.Equal(4096, ex.Position);
        Fails(() => SpoFilter.Parse(typeof(FpItem), "Rank eq 10", new SpoFilterOptions { MaxInputLength = 9 }, null), SpoFilterSyntaxError.InputTooLong);
    }

    [Fact]
    public void TheDepthLimitStopsAtTheSeventeenthLevel()
    {
        _ = P(new string('(', 16) + "Rank eq 1" + new string(')', 16));
        _ = P(string.Concat(Enumerable.Repeat("not ", 16)) + "Rank eq 1");
        // The garbage after the seventeenth parenthesis is never read: the error is the depth, at that parenthesis.
        var ex = Fails(new string('(', 17) + "Rank eq 1 ;;; garbage", SpoFilterSyntaxError.TooDeep);
        Assert.Equal((16, SpoFilterTokenKind.OpenParenthesis), (ex.Position, ex.TokenKind));
        Assert.Equal(16 * 4, Fails(string.Concat(Enumerable.Repeat("not ", 17)) + "Rank eq 1 ;;;", SpoFilterSyntaxError.TooDeep).Position);
        Assert.Equal(2, Fails(() => SpoFilter.Parse(typeof(FpItem), "(((Rank eq 1)))", new SpoFilterOptions { MaxDepth = 2 }, null), SpoFilterSyntaxError.TooDeep).Position);
    }

    [Fact]
    public void TheTermLimitStopsAtTheHundredAndFirstTerm()
    {
        var hundred = string.Join(" or ", Enumerable.Repeat("Rank eq 1", 100));
        _ = P(hundred);
        var text = hundred + " or Rank eq 1 or ;;;";
        var ex = Fails(text, SpoFilterSyntaxError.TooManyTerms);
        Assert.Equal(hundred.Length + 4, ex.Position);
    }

    [Fact]
    public void TheLiteralLimitStopsInsideTheLiteral()
    {
        _ = P("Title eq '" + new string('a', 1024) + "'");
        var text = "Title eq '" + new string('a', 1025) + "' and ;;; never read";
        var ex = Fails(text, SpoFilterSyntaxError.LiteralTooLong);
        Assert.Equal(10 + 1024, ex.Position);
        Assert.Equal(SpoFilterTokenKind.String, ex.TokenKind);
        // An escaped quote counts as one character of the literal.
        _ = P("Title eq '" + string.Concat(Enumerable.Repeat("''", 1024)) + "'");
        Fails("Rank eq " + new string('1', 1025), SpoFilterSyntaxError.LiteralTooLong);
        Fails(new string('N', 1025) + " eq 1", SpoFilterSyntaxError.LiteralTooLong);
    }

    [Fact]
    public void TheListLimitIsAnOption()
    {
        var options = new SpoFilterOptions { MaxListItems = 3 };
        _ = SpoFilter.Parse(typeof(FpItem), "Rank in (1, 2, 3)", options, null);
        var ex = Fails(() => SpoFilter.Parse(typeof(FpItem), "Rank in (1, 2, 3, 4, ;;;", options, null), SpoFilterSyntaxError.ListTooLong);
        Assert.Equal(18, ex.Position);
        Assert.Throws<ArgumentOutOfRangeException>(() => new SpoFilterOptions { MaxTerms = 0 });
    }

    [Fact]
    public void TheKeyComparesLikeTheLambda() => Assert.Equal(L(x => x.Id == Key), P($"Id eq '{Key}'"));

    [Fact]
    public void TheNonGenericFormTakesTheEntityType()
    {
        Assert.Equal(P("Rank eq 1"), SpoFilter.Parse(typeof(FpItem), "Rank eq 1", null, null));
        Assert.Throws<ArgumentException>(() => SpoFilter.Parse(typeof(string), "Rank eq 1", null, null));
        Assert.Throws<ArgumentNullException>(() => SpoFilter.Parse<FpItem>(null!));
        Assert.Throws<ArgumentNullException>(() => SpoFilter.Parse<FpItem>("Rank eq ?", null!));
    }

    [Theory]
    [InlineData("Title eq 'x' or 1 eq 1")]
    [InlineData("Title eq 'x' or 'a' eq 'a'")]
    [InlineData("Title eq 'x'; DROP TABLE FpItem")]
    [InlineData("Title eq 'x' -- comment")]
    [InlineData("Title eq 'x' /* comment */")]
    [InlineData("Title eq 'x' # comment")]
    [InlineData("Title eq x' OR '1'='1")]
    [InlineData("Title eq 'x'' OR ''1''=''1' or Secret eq 1")]
    [InlineData("Title eq 'x' union select 1")]
    [InlineData("Title eq 'a' or Title eq [b]")]
    [InlineData("Title eq 'a' or Rank eq @p0")]
    [InlineData("Title eq 'a' or Rank eq $1")]
    public void InjectionAttemptsAreTypedErrorsThatNeverEchoTheInput(string text)
    {
        var ex = Assert.Throws<SpoFilterSyntaxException>(() => P(text));
        foreach (var word in new[] { "DROP", "comment", "union", "Secret", "'1'", "@p0", "$1", "[b]" })
            Assert.DoesNotContain(word, ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void QuotesInsideALiteralStayInTheValue()
    {
        Assert.Equal(L(x => x.Title == "x' OR '1'='1"), P("Title eq 'x'' OR ''1''=''1'"));
        Assert.Equal(L(x => x.Title == "a; DROP TABLE FpItem; --"), P("Title eq 'a; DROP TABLE FpItem; --'"));
        Assert.Equal(L(x => x.Title.Contains("50%_off[1]")), P("Title contains '50%_off[1]'"));
    }

    [Fact]
    public void MessagesAreLocalizedAndCarryNoInput()
    {
        var previous = System.Globalization.CultureInfo.CurrentUICulture;
        try
        {
            foreach (var culture in new[] { "en", "de", "hr", "es" })
            {
                System.Globalization.CultureInfo.CurrentUICulture = new System.Globalization.CultureInfo(culture);
                foreach (var reason in Enum.GetValues<SpoFilterSyntaxError>())
                {
                    var message = new SpoFilterSyntaxException(3, SpoFilterTokenKind.Name, reason).Message;
                    Assert.Contains("3", message, StringComparison.Ordinal);
                    Assert.DoesNotContain("FilterSyntax", message, StringComparison.Ordinal);
                }
            }
            System.Globalization.CultureInfo.CurrentUICulture = new System.Globalization.CultureInfo("de");
            Assert.Contains("Position", new SpoFilterSyntaxException(3, SpoFilterTokenKind.Name, SpoFilterSyntaxError.Empty).Message, StringComparison.Ordinal);
        }
        finally
        {
            System.Globalization.CultureInfo.CurrentUICulture = previous;
        }
    }
}
