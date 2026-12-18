// The NativeAOT sample: decodes a block and evaluates a script. Exit code 0 means both gave the expected result.
using Chrysalis.Codec;
using Chrysalis.Codec.Serialization;
using Chrysalis.Codec.Types.Cardano.Core;
using Chrysalis.Plutus.Text;
using Chrysalis.Plutus.Types;
using Chrysalis.Plutus.VM.EvalTx;
using Chrysalis.Plutus.VM.Models;

// A Preprod block; its hash, slot and transaction count are those of src/Chrysalis.Network.Tests/Fixtures/Preprod/README.md.
BlockWithEra envelope = CborSerializer.Deserialize<BlockWithEra>(File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "block.cbor")));
string block = $"{envelope.Block.Hash} slot {envelope.Block.Slot} transactions {envelope.Block.TransactionBodies.Count()}";
Console.WriteLine($"block {block}");

(Term<DeBruijn> result, ExUnitsResult units) = Evaluator.EvaluateTerm(
    UplcParser.ParseToDeBruijn("(program 1.0.0 [ (lam x [ [ (builtin addInteger) x ] (con integer 2) ]) (con integer 40) ])").Term);
string script = UplcParser.PrettyPrint(result);
Console.WriteLine($"script {script} mem {units.Mem} steps {units.Steps}");

bool expected = block == "9591364785ece36f37ea2cc60f30ebf4def35c4baf36d6855f52e6c6091c1bf7 slot 139039773 transactions 1"
    && script == "(con integer 42)";
return expected ? 0 : 1;
