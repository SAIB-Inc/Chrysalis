using Chrysalis.Plutus.Cek;
using Chrysalis.Plutus.Flat;
using Chrysalis.Plutus.Text;
using Chrysalis.Plutus.VM.EvalTx;
using Chrysalis.Plutus.VM.Models;
using Xunit;

namespace Chrysalis.Plutus.Test;

/// <summary>L1-T3b: a script that fails carries what its trace calls said, in the order it said them.</summary>
public sealed class TraceTests
{
    private const string Trace = "(force (builtin trace))";

    [Fact]
    public void FailedScript_CarriesItsTraces()
    {
        EvaluationException failure = Assert.ThrowsAny<EvaluationException>(() => Evaluate($"(force [{Trace} (con string \"x\") (delay (force [{Trace} (con string \"y\") (delay (error))]))])"));
        Assert.Equal(["x", "y"], failure.Traces);
    }

    [Fact]
    public void ScriptThatReturnsANonUnitValue_CarriesItsTraces()
    {
        EvaluationException failure = Assert.ThrowsAny<EvaluationException>(() => Evaluate($"[{Trace} (con string \"x\") (con integer 1)]"));
        Assert.Equal(["x"], failure.Traces);
    }

    [Fact]
    public void FailedScriptWithoutATrace_CarriesNone()
    {
        EvaluationException failure = Assert.ThrowsAny<EvaluationException>(() => Evaluate("(error)"));
        Assert.Empty(failure.Traces);
    }

    [Theory]
    [InlineData("(con integer 0)")]
    [InlineData("(delay (con unit ()))")]
    public void TraceRefusesANonStringMessage(string message) =>
        Assert.ThrowsAny<EvaluationException>(() => Evaluate($"[{Trace} {message} (con unit ())]"));

    private static EvaluationResult Evaluate(string term)
    {
        byte[][] none = [];
        return Evaluator.EvaluateScript(FlatEncoder.EncodeProgram(UplcParser.NameToDeBruijn(UplcParser.Parse($"(program 1.0.0 {term})"))), none, 3, 11);
    }
}
