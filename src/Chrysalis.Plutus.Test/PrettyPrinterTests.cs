using System.Globalization;
using System.Reflection;
using System.Text;
using Chrysalis.Plutus.Flat;
using Chrysalis.Plutus.Text;
using Chrysalis.Plutus.Types;
using Xunit;

namespace Chrysalis.Plutus.Test;

public sealed class PrettyPrinterTests
{
    // Every program of the conformance corpus, input and result, read back from its printed text.
    [Fact]
    public void CorpusProgramsReadBackFromTheirText()
    {
        int programs = 0;
        foreach (object row in ConformanceTests.DiscoverTests())
        {
            object?[] cells = row is ITheoryDataRow data ? data.GetData() : (object?[])row;
            if (cells is not [string testCase, string form])
            {
                continue;
            }

            string input = ConformanceTests.Input(testCase, form);
            string expected = File.ReadAllText(input + ".expected").Trim();
            if (expected == "parse/decode error")
            {
                continue;
            }

            ReadsBack(input, form);
            programs++;
            if (expected != "evaluation failure")
            {
                ReadsBack(input + ".expected", form);
                programs++;
            }
        }

        Assert.True(programs > 0, "no corpus program was read");
    }

    private static void ReadsBack(string path, string form)
    {
        Program<DeBruijn> program = form == "uplc"
            ? UplcParser.ParseToDeBruijn(File.ReadAllText(path))
            : FlatDecoder.DecodeProgram(File.ReadAllBytes(path));
        Program<DeBruijn> back = UplcParser.ParseToDeBruijn(PrettyPrinter.Print(program));
        Assert.True(back.Version == program.Version && ConformanceTests.SameTerm(program.Term, back.Term), path);
    }

    // Plutus writes a constant's type once and its items bare (PlutusCore/Pretty/PrettyConst.hs).
    [Theory]
    [InlineData("(program 1.1.0 (con (list integer) [1, 2]))")]
    [InlineData("(program 1.1.0 (con (pair integer bool) (1, True)))")]
    [InlineData("(program 1.1.0 (con (list (list integer)) [[1], [2, 3]]))")]
    [InlineData("(program 1.1.0 (con (array integer) [1, 2]))")]
    [InlineData("(program 1.1.0 (con (list (pair data string)) [(I 1, \"a\")]))")]
    [InlineData("(program 1.1.0 (lam i0 (lam i1 [i0 i1])))")]
    public void TextPrintsBackAsWritten(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        Assert.Equal(text, PrettyPrinter.Print(UplcParser.ParseToDeBruijn(text)));
    }

    [Fact]
    public void FreeVariablesStayFree()
    {
        string text = PrettyPrinter.Print(new LambdaTerm<DeBruijn>(new DeBruijn(0), new ApplyTerm<DeBruijn>(new VarTerm<DeBruijn>(new DeBruijn(2)), new VarTerm<DeBruijn>(new DeBruijn(0)))));
        Assert.Equal("(lam i0 [free1 i1])", text);
        _ = Assert.Throws<ConvertException>(() => UplcParser.ParseToDeBruijn($"(program 1.1.0 {text})"));
    }

    [Fact]
    public void AnEscapeBeforeAHexDigitIsClosed()
    {
        ConstTerm<DeBruijn> term = new(new StringConstant("\u0001a"));
        string text = PrettyPrinter.Print(new Program<DeBruijn>(new ProgramVersion(1, 1, 0), term));
        Assert.Equal(@"(program 1.1.0 (con string ""\x01\&a""))", text);
        Assert.Equal(term, UplcParser.ParseToDeBruijn(text).Term);
    }

    // The minus is set as well, so the run does not hang on the culture data the machine has.
    [Fact]
    public void NumbersIgnoreTheThreadCulture()
    {
        const string text = "(program 1.1.0 (constr 0 (con integer -5) (con data (Constr -1 [I -6])) (con value [(#aa, [(#01, -7)])])))";
        CultureInfo previous = CultureInfo.CurrentCulture;
        CultureInfo swedish = new("sv-SE") { NumberFormat = { NegativeSign = "\u2212" } };
        CultureInfo.CurrentCulture = swedish;
        try
        {
            Assert.Equal(text, PrettyPrinter.Print(UplcParser.ParseToDeBruijn(text)));
        }
        finally
        {
            CultureInfo.CurrentCulture = previous;
        }
    }

    [Fact]
    public Task DeepDelayTextPrints() => ChildProcess.RunAsync(typeof(PrettyPrinterTests), nameof(DeepDelayPrintChild));

    [Fact(Explicit = true)]
    [Trait("Category", "Integration")]
    public void DeepDelayPrintChild() => ChildProcess.OnOneMegabyteStack(static () =>
    {
        const int levels = 200_000;
        string text = "(program 1.0.0 " + string.Concat(Enumerable.Repeat("(delay ", levels)) + "(con unit ())" + new string(')', levels) + ")";
        Assert.Equal(text, PrettyPrinter.Print(UplcParser.ParseToDeBruijn(text)));
    });

    // Printing runs on a stack of its own; a term nested deeper than a stack holds throws there instead of ending the process. The walk
    // is called here on the child's 1 MiB stack, so 100,000 levels are past it: a chain of delays, and constants of nested data lists,
    // of nested list items (under a shallow type) and of a nested list type.
    [Fact]
    public Task TooDeepATermThrows() => ChildProcess.RunAsync(typeof(PrettyPrinterTests), nameof(TooDeepATermChild));

    [Fact(Explicit = true)]
    [Trait("Category", "Integration")]
    public void TooDeepATermChild() => ChildProcess.OnOneMegabyteStack(static () =>
    {
        Term<DeBruijn> delays = new ConstTerm<DeBruijn>(UnitConstant.Instance);
        UplcData data = new UplcDataInteger(0);
        Constant list = UnitConstant.Instance;
        ConstantType type = ConstantType.PlutusUnit;
        for (int i = 0; i < 100_000; i++)
        {
            delays = new DelayTerm<DeBruijn>(delays);
            data = new UplcDataList([data]);
            list = new ListConstant(ConstantType.PlutusUnit, [list]);
            type = new ListType(type);
        }

        MethodInfo walk = typeof(PrettyPrinter).GetMethod("PrintTerm", BindingFlags.Static | BindingFlags.NonPublic)!;
        Action<StringBuilder, Term<DeBruijn>, int> print = walk.CreateDelegate<Action<StringBuilder, Term<DeBruijn>, int>>();
        Assert.Multiple(
            () => Assert.Throws<InsufficientExecutionStackException>(() => print(new StringBuilder(), delays, 0)),
            () => Assert.Throws<InsufficientExecutionStackException>(() => print(new StringBuilder(), new ConstTerm<DeBruijn>(list), 0)),
            () => Assert.Throws<InsufficientExecutionStackException>(() => print(new StringBuilder(), new ConstTerm<DeBruijn>(new ListConstant(type, [])), 0)),
            () => Assert.Throws<InsufficientExecutionStackException>(() => print(new StringBuilder(), new ConstTerm<DeBruijn>(new DataConstant(data)), 0)));
    });
}
