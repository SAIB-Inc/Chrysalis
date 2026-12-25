using Chrysalis.Plutus.Text;
using Chrysalis.Plutus.Types;
using Xunit;

namespace Chrysalis.Plutus.Test;

public sealed class ParserTests
{
    // Plutus reads every bracketed literal as inBrackets (p `sepBy` symbol ","), which reads an item after each comma (Parser/Builtin.hs:102-109,119-127,181-183).
    [Theory]
    [InlineData("(con (list integer) [1,])")]
    [InlineData("(con (array integer) [1,])")]
    [InlineData("(con value [(#aa, [(#01, 1)]),])")]
    [InlineData("(con value [(#aa, [(#01, 1),])])")]
    [InlineData("(con data (List [I 1,]))")]
    [InlineData("(con data (Map [(I 1, I 2),]))")]
    [InlineData("(con data (Constr 0 [I 1,]))")]
    public void ListLiteralsRefuseATrailingComma(string constant)
    {
        ArgumentNullException.ThrowIfNull(constant);
        _ = UplcParser.Parse($"(program 1.1.0 {constant.Replace(",]", "]", StringComparison.Ordinal)})");
        _ = Assert.Throws<ParseException>(() => UplcParser.Parse($"(program 1.1.0 {constant})"));
    }

    // Plutus reads each of these: a nested block comment, `( )`, a sign then a space, a negative Constr tag, a backtick-quoted name, and form feed and vertical tab as spaces.
    [Theory]
    [InlineData("(program 1.0.0 {- a {- b -} -} (con unit ()))")]
    [InlineData("(program 1.0.0 (con unit ( )))")]
    [InlineData("(program 1.0.0 (con integer - 5))")]
    [InlineData("(program 1.0.0 (con data (Constr -1 [])))")]
    [InlineData("(program 1.0.0 (lam `x$y` `x$y`))")]
    [InlineData("(program 1.0.0\f(con unit ())\v)")]
    public void PlutusTextParses(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        Assert.NotNull(UplcParser.Parse(text));
    }

    [Fact]
    public void LongNamesStayWhole()
    {
        string name = new('a', 130);
        LambdaTerm<DeBruijn> lambda = Assert.IsType<LambdaTerm<DeBruijn>>(UplcParser.ParseToDeBruijn($"(program 1.0.0 (lam {name} {name}))").Term);
        Assert.Equal(new VarTerm<DeBruijn>(new DeBruijn(1)), lambda.Body);
    }

    // Plutus reserves no word (Parser/ParserCommon.hs:215-222): each word of the lexer's keyword table is a name, as a binder and as a variable in every term form.
    [Theory]
    [InlineData("lam")]
    [InlineData("delay")]
    [InlineData("force")]
    [InlineData("builtin")]
    [InlineData("con")]
    [InlineData("error")]
    [InlineData("program")]
    [InlineData("constr")]
    [InlineData("case")]
    [InlineData("True")]
    [InlineData("False")]
    [InlineData("I")]
    [InlineData("B")]
    [InlineData("List")]
    [InlineData("Map")]
    [InlineData("Constr")]
    [InlineData("list")]
    [InlineData("pair")]
    [InlineData("array")]
    public void KeywordsAreNames(string keyword)
    {
        ArgumentNullException.ThrowIfNull(keyword);
        LambdaTerm<DeBruijn> lambda = Assert.IsType<LambdaTerm<DeBruijn>>(UplcParser.ParseToDeBruijn($"(program 1.0.0 (lam {keyword} {keyword}))").Term);
        Assert.Equal(new VarTerm<DeBruijn>(new DeBruijn(1)), lambda.Body);
        string expected = PrettyPrinter.Print(UplcParser.ParseToDeBruijn(NameInEveryForm("x")));
        Assert.Equal(expected, PrettyPrinter.Print(UplcParser.ParseToDeBruijn(NameInEveryForm(keyword))));
    }

    private static string NameInEveryForm(string name) => $"(program 1.1.0 (lam {name} [ (force {name}) (delay {name}) (constr 0 {name}) (case {name} {name}) ]))";

    [Fact]
    public void ErrorInParenthesesIsStillTheErrorTerm()
    {
        LambdaTerm<DeBruijn> lambda = Assert.IsType<LambdaTerm<DeBruijn>>(UplcParser.ParseToDeBruijn("(program 1.0.0 (lam error [ (error) error ]))").Term);
        ApplyTerm<DeBruijn> apply = Assert.IsType<ApplyTerm<DeBruijn>>(lambda.Body);
        _ = Assert.IsType<ErrorTerm<DeBruijn>>(apply.Function);
        Assert.Equal(new VarTerm<DeBruijn>(new DeBruijn(1)), apply.Argument);
    }

    // Plutus reads a string literal character by character as Haskell's readLitChar does; the second value is the one plutus gives.
    [Theory]
    [InlineData(@"""X\xD800Z""", "X\uFFFDZ")]
    [InlineData(@"""\x41BC""", "\u41BC")]
    [InlineData(@"""\o1234""", "\u029C")]
    [InlineData(@"""\'""", "'")]
    [InlineData(@"""\^A""", "\u0001")]
    [InlineData(@"""a\&1""", "a1")]
    [InlineData(@"""\SOx""", "\u000Ex")]
    [InlineData(@"""\X41""", "A")]
    [InlineData(@"""\55296""", "\uFFFD")]
    public void StringEscapesFollowReadLitChar(string literal, string expected)
    {
        ArgumentNullException.ThrowIfNull(literal);
        ArgumentNullException.ThrowIfNull(expected);
        ConstTerm<Name> term = Assert.IsType<ConstTerm<Name>>(UplcParser.Parse($"(program 1.0.0 (con string {literal}))").Term);
        Assert.Equal(expected, Assert.IsType<StringConstant>(term.Value).Value);
    }

    [Theory]
    [InlineData("(program 1.0.99999999999 (con unit ()))")]
    [InlineData(@"(program 1.0.0 (con string ""\1114112""))")]
    [InlineData(@"(program 1.0.0 (con string ""\u0041""))")]
    public void MalformedTextThrowsParseException(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        _ = Assert.Throws<ParseException>(() => UplcParser.Parse(text));
    }

    [Fact]
    public void MlResultLiteralsAreRefused() => _ = Assert.Throws<ParseException>(() => UplcParser.Parse("(program 1.0.0 (con bls12_381_mlresult 0x))"));

    [Fact]
    public void ParseErrorsNameTheTokenText()
    {
        ParseException error = Assert.Throws<ParseException>(() => UplcParser.Parse("(program 1.0.0 (lam 5 x))"));
        Assert.Contains("'5'", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ParseExceptionNamesThePosition() => Assert.Equal(20, Assert.Throws<ParseException>(() => UplcParser.Parse("(program 1.0.0 (lam 5 x))")).Position);

    private sealed record ForeignData : UplcData;

    [Fact]
    public void PrintingUnknownDataThrows() => _ = Assert.Throws<InvalidOperationException>(() => PrettyPrinter.Print(new ConstTerm<DeBruijn>(new DataConstant(new ForeignData()))));

    [Fact]
    public Task DeepDelayTextParses() => ChildProcess.RunAsync(typeof(ParserTests), nameof(DeepDelayChild));

    [Fact(Explicit = true)]
    [Trait("Category", "Integration")]
    public void DeepDelayChild() => ChildProcess.OnOneMegabyteStack(static () =>
    {
        const int levels = 200_000;
        string text = "(program 1.0.0 " + string.Concat(Enumerable.Repeat("(delay ", levels)) + "(con unit ())" + new string(')', levels) + ")";
        Assert.NotNull(UplcParser.Parse(text));
        Term<DeBruijn> current = UplcParser.ParseToDeBruijn(text).Term;
        int depth = 0;
        while (current is DelayTerm<DeBruijn> delay)
        {
            depth++;
            current = delay.Body;
        }

        Assert.Equal(levels, depth);
    });

    // Parsing and naming by index run on a stack of their own; a program nested deeper than a stack holds throws there instead of ending
    // the process. Here the walks run on the child's 1 MiB stack, so 100,000 levels are past it: of delays, of list types and of data lists.
    [Fact]
    public Task TooDeepAProgramThrows() => ChildProcess.RunAsync(typeof(ParserTests), nameof(TooDeepAProgramChild));

    [Fact(Explicit = true)]
    [Trait("Category", "Integration")]
    public void TooDeepAProgramChild() => ChildProcess.OnOneMegabyteStack(static () =>
    {
        const int levels = 100_000;
        string text = "(program 1.0.0 " + string.Concat(Enumerable.Repeat("(delay ", levels)) + "(con unit ())" + new string(')', levels) + ")";
        string types = "(program 1.0.0 (con " + string.Concat(Enumerable.Repeat("(list ", levels));
        string data = "(program 1.0.0 (con data (" + string.Concat(Enumerable.Repeat("List [", levels));
        Term<Name> named = new ConstTerm<Name>(UnitConstant.Instance);
        for (int i = 0; i < levels; i++)
        {
            named = new DelayTerm<Name>(named);
        }

        Assert.Multiple(
            () => Assert.Throws<InsufficientExecutionStackException>(() => new Parser(text).ParseProgram()),
            () => Assert.Throws<InsufficientExecutionStackException>(() => new Parser(types).ParseProgram()),
            () => Assert.Throws<InsufficientExecutionStackException>(() => new Parser(data).ParseProgram()),
            () => Assert.Throws<InsufficientExecutionStackException>(() => new DeBruijnConverter().Convert(new Program<Name>(new ProgramVersion(1, 0, 0), named))));
    });
}
