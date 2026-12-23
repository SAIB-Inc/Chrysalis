// Runs a Plutus V3 script on the built-in VM: it passes for 42 and fails for any other number, and the units it used are printed.
using Chrysalis.Plutus.Cek;
using Chrysalis.Plutus.Flat;
using Chrysalis.Plutus.Text;
using Chrysalis.Plutus.Types;
using Chrysalis.Plutus.VM.EvalTx;
using Chrysalis.Plutus.VM.Models;

// A V3 script gets one argument, the script context; this one reads it as a number to stay short.
byte[] script = FlatEncoder.EncodeProgram(UplcParser.ParseToDeBruijn(
    "(program 1.0.0 (lam ctx (force [(force (builtin ifThenElse)) [(builtin equalsInteger) (con integer 42) [(builtin unIData) ctx]] (delay (con unit ())) (delay (error))])))"));

ExUnitsResult Run(int number) => Evaluator.EvaluateScript(script, [new UplcDataInteger(number)], 3, Evaluator.LatestProtocolVersion);

ExUnitsResult used = Run(42);
Console.WriteLine($"42: passes, {used.Mem} memory and {used.Steps} steps");
try
{
    _ = Run(7);
    return 1;
}
catch (EvaluationException failure)
{
    Console.WriteLine($"7: refused, {failure.Message}");
    return 0;
}
