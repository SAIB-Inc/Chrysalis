using BenchmarkDotNet.Attributes;
using Chrysalis.Plutus.Cek;
using Chrysalis.Plutus.Flat;
using Chrysalis.Plutus.Types;

namespace Chrysalis.Benchmarks;

/// <summary>Shows what it costs to decode one Plutus script from its Flat bytes and to evaluate it.</summary>
[MemoryDiagnoser]
public class PlutusBenchmarks
{
    private readonly byte[] script = Fixtures.Read("../data/plutus_use_cases/auction_1-1.flat");
    private readonly Term<DeBruijn> term;

    public PlutusBenchmarks() => term = FlatDecoder.DecodeProgram(script).Term;

    [Benchmark] public Program<DeBruijn> DecodeScript() => FlatDecoder.DecodeProgram(script);

    [Benchmark] public Term<DeBruijn> EvaluateScript() => new CekMachine(ExBudget.Unlimited).Run(term);
}
