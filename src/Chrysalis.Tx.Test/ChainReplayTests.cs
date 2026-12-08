using System.Security.Cryptography;
using System.Text.Json;
using Chrysalis.Codec;
using Chrysalis.Codec.Serialization;
using Chrysalis.Codec.Types.Cardano.Core;
using Chrysalis.Codec.Types.Cardano.Core.Protocol;
using Chrysalis.Codec.Types.Cardano.Core.Transaction;
using Chrysalis.Codec.Types.Cardano.Core.TransactionWitness;
using Chrysalis.Plutus.Cek;
using Chrysalis.Plutus.VM.Models;
using Chrysalis.Tx.Extensions;
using Chrysalis.Tx.Models;
using Chrysalis.Tx.Models.Cbor;
using Chrysalis.Tx.Test.Cli;
using Chrysalis.Tx.Test.Fees;
using Chrysalis.Wallet.Utils;
using Xunit;

namespace Chrysalis.Tx.Test;

/// <summary>Replays public mainnet script transactions, committed with the outputs they spend, against the chain's verdicts.</summary>
public sealed class ChainReplayTests
{
    private const string ManifestSha256 = "23f74199d298be694b933b36c02c75957b05caa4772a41abba656f58e8d276e7";
    private static readonly string Root = Path.Combine(AppContext.BaseDirectory, "TestData", "chain");
    private static readonly Lazy<(JsonElement Manifest, ChainCase[] Cases)> Corpus = new(Load);

    /// <summary>The corpus's transactions are the chain's: each id is its body's hash, each pin lies in the source's range and each case carries exactly the outputs it spends or references, with all three languages present.</summary>
    [Fact]
    public void CorpusTransactionsAreTheChains()
    {
        (JsonElement manifest, ChainCase[] cases) = Corpus.Value;
        string[] pinned = [.. manifest.GetProperty("transactions").EnumerateArray().Select(pin => pin.GetProperty("id").GetString()!)];
        Assert.Equal(cases.Length, pinned.Distinct().Count());
        Assert.Equal(pinned.Order(), cases.Select(chain => chain.Id).Order());
        JsonElement source = manifest.GetProperty("source");
        foreach (ChainCase chain in cases)
        {
            Assert.Equal(chain.Id, chain.Tx.Body.Hash.ToString(), ignoreCase: true);
            Assert.Equal(32, Convert.FromHexString(chain.Pin.GetProperty("block").GetString()!).Length);
            Assert.InRange(chain.Pin.GetProperty("slot").GetUInt64(), source.GetProperty("first").GetProperty("slot").GetUInt64(), source.GetProperty("last").GetProperty("slot").GetUInt64());
            HashSet<(string, ulong)> spent = [.. chain.Body.Inputs.Concat(chain.Body.ReferenceInputs is { } references ? (IEnumerable<TransactionInput>)references : []).Select(Outref)];
            Assert.True(spent.SetEquals(chain.Utxos.Select(utxo => Outref(utxo.Outref))) && spent.Count == chain.Utxos.Count, chain.Id);
        }
        Assert.Equal([1, 2, 3], cases.SelectMany(Languages).Distinct().Order());
    }

    /// <summary>A Plutus transaction the chain accepted passes our evaluation, with each redeemer inside the units it declared.</summary>
    [Fact]
    public void ScriptTransactionsGetTheChainsVerdictWithinTheirUnits()
    {
        (JsonElement manifest, ChainCase[] cases) = Corpus.Value;
        CostMdls costModels = Assert.IsType<CostMdls>(CliVectors.Load(CliVectors.Root).Parameters(CliVectors.G1).CostModelsForScriptLanguage);
        int protocolMajor = manifest.GetProperty("source").GetProperty("protocolMajor").GetInt32();
        foreach (ChainCase chain in cases)
        {
            Assert.True(Passes(chain, costModels, protocolMajor) == chain.Tx.IsValid, chain.Id);
        }
    }

    /// <summary>Each transaction's integrity hash is the ledger's: its redeemers and datums, then a view for each language its redeemers run.</summary>
    [Fact]
    public void IntegrityHashesAreTheLedgers()
    {
        CostMdls costModels = Assert.IsType<CostMdls>(CliVectors.Load(CliVectors.Root).Parameters(CliVectors.G1).CostModelsForScriptLanguage);
        foreach (ChainCase chain in Corpus.Value.Cases)
        {
            int[] languages = Languages(chain);
            TestContext.Current.TestOutputHelper?.WriteLine($"{chain.Id}: {string.Join('+', languages)}");
            byte[] actual = chain.Tx.Body.ScriptDataHash?.ToArray() ?? [];
            Assert.True(actual.AsSpan().SequenceEqual(BuilderFeeTests.LedgerScriptDataHash(chain.Tx, costModels, languages)), chain.Id);
            byte[] views = TransactionBuilderExtensions.LanguageViews(costModels, languages.Aggregate(0, (bits, version) => bits | (1 << (version - 1))));
            byte[] datums = chain.Witnesses.PlutusDataSet is { Count: > 0 } set ? set.Raw.ToArray() : [];
            Assert.True(actual.AsSpan().SequenceEqual(HashUtil.Blake2b256([.. chain.Witnesses.Redeemers?.Raw.ToArray() ?? [], .. datums, .. views])), chain.Id);
        }
    }

    private static (JsonElement, ChainCase[]) Load()
    {
        byte[] manifestBytes = File.ReadAllBytes(Path.Combine(Root, "manifest.json"));
        Assert.Equal(ManifestSha256, Convert.ToHexStringLower(SHA256.HashData(manifestBytes)));
        using JsonDocument manifest = JsonDocument.Parse(manifestBytes, new JsonDocumentOptions { AllowDuplicateProperties = false });
        _ = CliVectors.CheckFiles(Root, manifest.RootElement.GetProperty("files"), name => name is "manifest.json" or ".gitattributes");
        Dictionary<string, JsonElement> pins = manifest.RootElement.GetProperty("transactions").EnumerateArray()
            .ToDictionary(pin => pin.GetProperty("id").GetString()!, pin => pin.Clone());
        using JsonDocument corpus = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(Root, "corpus.json")));
        List<ChainCase> cases = [];
        foreach (JsonElement record in corpus.RootElement.GetProperty("transactions").EnumerateArray())
        {
            string id = record.GetProperty("id").GetString()!;
            cases.Add(new ChainCase(id, pins[id], Assert.IsType<PostMaryTransaction>(Transaction.Read(Convert.FromHexString(record.GetProperty("tx").GetString()!), Era.Conway).Value),
                [.. record.GetProperty("utxos").EnumerateArray().Select(utxo => CborSerializer.Deserialize<ResolvedInput>(Convert.FromHexString(utxo.GetString()!)))]));
        }
        return (manifest.RootElement.Clone(), [.. cases]);
    }

    private static (string, ulong) Outref(TransactionInput input) => (input.TransactionId.ToString(), input.Index);

    /// <summary>The Plutus languages of the scripts the redeemers run.</summary>
    private static int[] Languages(ChainCase chain)
    {
        DataLookupTable table = DataLookupTable.FromTransaction(chain.Witnesses, chain.Utxos);
        return [.. ScriptContextBuilder.ExtractRedeemers(chain.Witnesses.Redeemers)
            .Select(redeemer => ScriptContextBuilder.FindScript(redeemer, chain.Body, chain.Utxos, table).Version).Distinct().Order()];
    }

    /// <summary>Whether evaluation accepts the transaction: one result per declared redeemer, each within its declared units. A script failure is a rejection; any other failure propagates.</summary>
    private static bool Passes(ChainCase chain, CostMdls costModels, int protocolMajor)
    {
        List<RedeemerInfo> declared = ScriptContextBuilder.ExtractRedeemers(chain.Witnesses.Redeemers);
        try
        {
            IReadOnlyList<EvaluationResult> results = ScriptContextBuilder.EvaluateTx(chain.Body, chain.Witnesses, chain.Utxos, SlotNetworkConfig.Mainnet, costModels, protocolMajor);
            return results.Count == declared.Count && results.Zip(declared).All(pair => pair.First.RedeemerTag == pair.Second.Tag && pair.First.Index == pair.Second.Index
                && pair.First.ExUnits.Mem <= pair.Second.ExUnitsMem && pair.First.ExUnits.Steps <= pair.Second.ExUnitsSteps);
        }
        catch (InvalidOperationException error) when (error.InnerException is EvaluationException)
        {
            return false;
        }
    }

    private sealed record ChainCase(string Id, JsonElement Pin, PostMaryTransaction Tx, List<ResolvedInput> Utxos)
    {
        public ConwayTransactionBody Body => Assert.IsType<ConwayTransactionBody>(Tx.Body.Value);

        public PostAlonzoTransactionWitnessSet Witnesses => Assert.IsType<PostAlonzoTransactionWitnessSet>(Tx.Witnesses.Value);
    }
}
