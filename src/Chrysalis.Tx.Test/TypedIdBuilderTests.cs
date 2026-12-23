using Chrysalis.Codec.Serialization;
using Chrysalis.Codec.Types;
using Chrysalis.Codec.Types.Cardano.Core.Certificates;
using Chrysalis.Codec.Types.Cardano.Core.Common;
using Chrysalis.Codec.Types.Cardano.Core.Scripts;
using Chrysalis.Codec.Types.Cardano.Core.Transaction;
using Chrysalis.Codec.Types.Cardano.Core.TransactionWitness;
using Chrysalis.Tx.Builders;
using Chrysalis.Tx.Models.Cbor;
using Chrysalis.Tx.Extensions;
using Chrysalis.Tx.Test.Cli;
using Chrysalis.Tx.Test.Providers;
using Xunit;

namespace Chrysalis.Tx.Test;

/// <summary>Pins what the typed ids must not change: the built bytes, and the order of the redeemers among the keys that carry one.</summary>
public sealed class TypedIdBuilderTests
{
    // Mixed-case text of the ids: a builder that took text parsed either case.
    private static readonly string PolicyText = string.Concat(Enumerable.Repeat("aB", 28));
    private static readonly string SignerText = string.Concat(Enumerable.Repeat("Cd", 28));
    private static readonly string PoolText = string.Concat(Enumerable.Repeat("eF", 28));
    private static readonly string Hash32Text = string.Concat(Enumerable.Repeat("0A", 32));
    private static readonly string OtherHash32Text = string.Concat(Enumerable.Repeat("b1", 32));
    private static readonly string Account = "E1" + string.Concat(Enumerable.Repeat("07", 28));

    // The bytes the base's builders gave for these rows through their text forms, recorded before any production edit and kept here.
    // Row 3 gives its redeemer for the opaque script, whose hash is not the minted policy; a redeemer with no item in the body is left out, so row 3 pins a witness set without redeemers.
    private static readonly string[] Expected =
    [
        "84a400d901028182582001010101010101010101010101010101010101010101010101010101010101010001818258390000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000001a003d0900021a00030d400ed9010281581ccdcdcdcdcdcdcdcdcdcdcdcdcdcdcdcdcdcdcdcdcdcdcdcdcdcdcdcda0f5f6",
        "84a500d901028182582001010101010101010101010101010101010101010101010101010101010101010001818258390000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000001a003d0900021a00030d400758200a0a0a0a0a0a0a0a0a0a0a0a0a0a0a0a0a0a0a0a0a0a0a0a0a0a0a0a0a0a0a0a0b5820b1b1b1b1b1b1b1b1b1b1b1b1b1b1b1b1b1b1b1b1b1b1b1b1b1b1b1b1b1b1b1b1a0f5f6",
        "84a500d901028182582001010101010101010101010101010101010101010101010101010101010101010001818258390000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000001a003d0900021a00030d4009a1581cababababababababababababababababababababababababababababa14100010ed9010281581ccdcdcdcdcdcdcdcdcdcdcdcdcdcdcdcdcdcdcdcdcdcdcdcdcdcdcdcda205a1820100820082000007d90102815820aa00000000000000000000000000000000000000000000000000000000000000f5f6",
        "84a500d901028182582001010101010101010101010101010101010101010101010101010101010101010001818258390000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000001a003d0900021a00030d4009a1581cababababababababababababababababababababababababababababa14101020ed9010281581ccdcdcdcdcdcdcdcdcdcdcdcdcdcdcdcdcdcdcdcdcdcdcdcdcdcdcdcda107d90102815820aa00000000000000000000000000000000000000000000000000000000000000f5f6",
        "84a500d901028182582001010101010101010101010101010101010101010101010101010101010101010001818258390000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000001a003d0900021a00030d4005a1581de107070707070707070707070707070707070707070707070707070707000ed9010281581ccdcdcdcdcdcdcdcdcdcdcdcdcdcdcdcdcdcdcdcdcdcdcdcdcdcdcdcda205a1820300820082000007d90102815820aa00000000000000000000000000000000000000000000000000000000000000f5f6",
        "84a500d901028182582001010101010101010101010101010101010101010101010101010101010101010001818258390000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000001a003d0900021a00030d4004d901028182008201581c000000000000000000000000000000000000000000000000000000000ed9010281581ccdcdcdcdcdcdcdcdcdcdcdcdcdcdcdcdcdcdcdcdcdcdcdcdcdcdcdcda205a1820200820082000007d90102815820aa00000000000000000000000000000000000000000000000000000000000000f5f6",
        "84a300d901028182582001010101010101010101010101010101010101010101010101010101010101010001828258390000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000001a003d090083581d60000000000000000000000000000000000000000000000000000000001a001e848058200a0a0a0a0a0a0a0a0a0a0a0a0a0a0a0a0a0a0a0a0a0a0a0a0a0a0a0a0a0a0a0a021a00030d40a0f5f6",
        "84a400d901028182582002020202020202020202020202020202020202020202020202020202020202020001818258390000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000001a003d0900021a00030d400ed9010281581ccdcdcdcdcdcdcdcdcdcdcdcdcdcdcdcdcdcdcdcdcdcdcdcdcdcdcdcda204d90102810105a18200008200820000f5f6",
        "84ab00d9010281825820313131313131313131313131313131313131313131313131313131313131313100018182581d6000000000000000000000000000000000000000000000000000000000821a0095cb82a1581c7fb5e4100a4521d55108c5a193f25691547cbdfe676deae925042ae1a1410001021a0002cafe05a1581df07fb5e4100a4521d55108c5a193f25691547cbdfe676deae925042ae10009a1581c7fb5e4100a4521d55108c5a193f25691547cbdfe676deae925042ae1a14100010b5820f662fd1373ddbc1e3a00b3ceff79ac6338bcf34af31126a4734d7085ab4e61d40dd90102818258203131313131313131313131313131313131313131313131313131313131313131010ed9010281581ccdcdcdcdcdcdcdcdcdcdcdcdcdcdcdcdcdcdcdcdcdcdcdcdcdcdcdcd1082581d60000000000000000000000000000000000000000000000000000000001a00481ac3111a0004307d12d9010281825820404040404040404040404040404040404040404040404040404040404040404000a105a28201008200821901f419fa648203008200821901f419fa64f5f6",
        "84a400d9010281825820313131313131313131313131313131313131313131313131313131313131313100018182581d60000000000000000000000000000000000000000000000000000000001a0095f2f7021a0002a38904d901028283028200581c00000000000000000000000000000000000000000000000000000000581cefefefefefefefefefefefefefefefefefefefefefefefefefefefef8304581cefefefefefefefefefefefefefefefefefefefefefefefefefefefef0aa0f5f6",
        "84a800d9010281825820313131313131313131313131313131313131313131313131313131313131313100018182581d60000000000000000000000000000000000000000000000000000000001a0095f0c5021a0002a5bb04d901028183028201581c7fb5e4100a4521d55108c5a193f25691547cbdfe676deae925042ae1581cefefefefefefefefefefefefefefefefefefefefefefefefefefefef0b5820597b5bf3d0f6cea4770542f0622193555d8864ab7b8268363a6d7083228e16b10dd90102818258203131313131313131313131313131313131313131313131313131313131313131011082581d60000000000000000000000000000000000000000000000000000000001a004852a7111a0003f899a205a18202008200821901f419fa6407d901028146450100002499f5f6",
        "84a400d9010281825820313131313131313131313131313131313131313131313131313131313131313100018282581d60000000000000000000000000000000000000000000000000000000001a001e848082581d6000000000000000000000000000000000000000000000000000000000821a00777e9fa1581cababababababababababababababababababababababababababababa1410101021a0002936109a1581cababababababababababababababababababababababababababababa1410101a0f5f6"
    ];

    public static IEnumerable<object[]> RowIds => Enumerable.Range(0, Rows.Length).Select(row => new object[] { row });

    // The low builder's script rows pin redeemers that keep 0 units, so they are built without the refusal of Build.
    private static readonly (string Name, Func<Task<byte[]>> Build)[] Rows =
    [
        ("AddRequiredSigner", () => Task.FromResult(Bytes(Simple().AddRequiredSigner(KeyHash.Parse(SignerText)).Build()))),
        ("body hash setters", () => Task.FromResult(Bytes(Simple().SetAuxiliaryDataHash(Hash32.Parse(Hash32Text)).SetScriptDataHash(Hash32.Parse(OtherHash32Text)).Build()))),
        ("AddMint policy, one signer", () => Task.FromResult(Bytes(Simple().AddMint(PolicyId.Parse(PolicyText), "00", 1, Opaque(), PlutusInt.Create(0), KeyHash.Parse(SignerText)).BuildPostMary()))),
        ("AddMint multi-asset, one signer", () => Task.FromResult(Bytes(Simple().AddMint(MintBuilder.Create().AddToken(PolicyId.Parse(PolicyText), "01", 2).Build(), Opaque(), PlutusInt.Create(0), KeyHash.Parse(SignerText)).BuildPostMary()))),
        ("AddWithdrawal script, one signer", () => Task.FromResult(Bytes(Simple().AddWithdrawal(Account, 0, Opaque(), PlutusInt.Create(0), KeyHash.Parse(SignerText)).BuildPostMary()))),
        ("AddCertificate script, one signer", () => Task.FromResult(Bytes(Simple().AddCertificate(StakeRegistration.Create(Credential.Create(1, new Hash28(new byte[28]))), Opaque(), PlutusInt.Create(0), KeyHash.Parse(SignerText)).BuildPostMary()))),
        ("WithDatumHash", () => Task.FromResult(Bytes(Simple().AddOutput(new OutputBuilder(BlockfrostTests.Address, Lovelace.Create(2_000_000)).WithDatumHash(DatumHash.Parse(Hash32Text))).Build()))),
        ("PlutusScriptRef, one signer", () => Task.FromResult(Bytes(new TransactionBuilder()
            .AddInput(new InputBuilder(Input(2, 0), Output(10_000_000)).PlutusScriptRef(ScriptHash.Parse(PolicyText), PlutusInt.Create(0), PlutusInt.Create(1), KeyHash.Parse(SignerText)))
            .AddOutput(Output(4_000_000)).SetFee(200_000).BuildPostMary()))),
        ("TxBuilder AddMint and AddWithdrawal by reference script hash, AddRequiredSigner", async () =>
            Bytes(await Builder().AddReferenceInput(Holder()).AddMint(PolicyId.Parse(Policy().HashHex().ToUpperInvariant()), new() { ["00"] = 1 }, Policy().Hash(), PlutusInt.Create(0))
                .AddWithdrawal("F0" + Policy().HashHex().ToUpperInvariant(), 0, Policy().Hash(), PlutusInt.Create(0)).AddRequiredSigner(KeyHash.Parse(SignerText)).CompleteAsync(TestContext.Current.CancellationToken))),
        ("TxBuilder AddDelegation and AddRetirePool", async () =>
            Bytes(await Builder().AddDelegation(Credential.Create(0, new Hash28(new byte[28])), PoolId.Parse(PoolText)).AddRetirePool(PoolId.Parse(PoolText), 10).CompleteAsync(TestContext.Current.CancellationToken))),
        ("TxBuilder AddDelegation script", async () =>
            Bytes(await Builder().AddDelegation(Credential.Create(1, new Hash28(Policy().Hash().AsSpan())), PoolId.Parse(PoolText), Policy(), PlutusInt.Create(0)).CompleteAsync(TestContext.Current.CancellationToken))),
        ("template mint policy", async () => Bytes(Assert.IsType<PostMaryTransaction>((await Template().AddMint((options, _) =>
        {
            options.Policy = PolicyId.Parse(PolicyText);
            options.Assets["01"] = 1;
        }).Build(eval: false)(0, TestContext.Current.CancellationToken)).Value)))
    ];

    [Theory]
    [MemberData(nameof(RowIds))]
    public async Task BuiltBytesAreUnchanged(int row) =>
        Assert.Equal(Expected[row], Convert.ToHexStringLower(await Rows[row].Build()));

    // The order among the keys that carry a redeemer: spend redeemers of one id at indices 2 and 10 and of a lower id, mint redeemers of policies given in descending order.
    [Fact]
    public void RedeemerOrderAmongGivenKeysIsKept()
    {
        RedeemerBuilder builder = new();
        TransactionBuilder body = new();
        (byte Id, ulong Index, int Data)[] spends = [(0x0A, 10, 4), (0x0A, 2, 3), (0x01, 7, 2), (0x01, 0, 1)];
        foreach ((byte id, ulong index, int data) in spends)
        {
            _ = builder.AddSpend(new InputBuilderResult(Input(id, index), Output(0), new() { RedeemerData = PlutusInt.Create(data) }));
            _ = body.AddInput(Input(id, index));
        }

        _ = builder.AddMint(PolicyId.Parse(new string('C', 56)), PlutusInt.Create(13)).AddMint(PolicyId.Parse(new string('b', 56)), PlutusInt.Create(12)).AddMint(PolicyId.Parse(new string('A', 56)), PlutusInt.Create(11));
        _ = body.AddMint(PolicyId.Parse(new string('C', 56)), "00", 1).AddMint(PolicyId.Parse(new string('b', 56)), "00", 1).AddMint(PolicyId.Parse(new string('A', 56)), "00", 1);

        RedeemerMap map = Assert.IsType<RedeemerMap>(builder.Build(body)?.Value);
        Dictionary<(int Tag, ulong Index), string> actual = map.Value.ToDictionary(entry => (entry.Key.Tag, entry.Key.Index), entry => Convert.ToHexString(CborSerializer.Serialize(entry.Value.Data)));
        Dictionary<(int Tag, ulong Index), string> expected = new()
        {
            [(0, 0)] = Data(1),
            [(0, 1)] = Data(2),
            [(0, 2)] = Data(3),
            [(0, 3)] = Data(4),
            [(1, 0)] = Data(11),
            [(1, 1)] = Data(12),
            [(1, 2)] = Data(13)
        };
        Assert.Equal(expected, actual);
    }

    // Assets without a policy fail the build and name the option; no assets and no policy leave the transaction as if the option were absent.
    [Fact]
    public async Task AMintOptionWithAssetsAndNoPolicyThrowsNamingTheOption()
    {
        InvalidOperationException error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Template().AddMint((options, _) => options.Assets["01"] = 1).Build(eval: false)(0, TestContext.Current.CancellationToken));
        Assert.Equal("A mint option has assets but no policy: set MintOptions.Policy.", error.Message);
    }

    [Fact]
    public async Task AMintOptionWithNoAssetsAndNoPolicyBuildsSilently()
    {
        byte[] plain = Bytes(Assert.IsType<PostMaryTransaction>((await Template().Build(eval: false)(0, TestContext.Current.CancellationToken)).Value));
        byte[] withOption = Bytes(Assert.IsType<PostMaryTransaction>((await Template().AddMint((_, _) => { }).Build(eval: false)(0, TestContext.Current.CancellationToken)).Value));
        Assert.Equal(plain, withOption);
    }

    // A signer given twice, from texts of different case, is one key in the fee's count of key witnesses.
    [Fact]
    public void ASignerGivenTwiceFromTextsOfDifferentCaseCountsOneKey()
    {
        TransactionBuilder builder = new TransactionBuilder().AddRequiredSigner(KeyHash.Parse(new string('a', 56))).AddRequiredSigner(KeyHash.Parse(new string('A', 56)));
        _ = Assert.Single(WitnessRequirements.FromBuilder(builder, []).VKeyHashes);
    }

    private static string Data(int number) => Convert.ToHexString(CborSerializer.Serialize(PlutusInt.Create(number)));

    private static byte[] Bytes(Transaction transaction) => CborSerializer.Serialize(Assert.IsType<PostMaryTransaction>(transaction.Value));

    private static TransactionInput Input(byte id, ulong index) => TransactionInput.Create(new TxId([.. Enumerable.Repeat(id, 32)]), index);

    private static AlonzoTransactionOutput Output(ulong lovelace) => AlonzoTransactionOutput.Create(AddressBytes.Create(new byte[57]), Lovelace.Create(lovelace), null);

    // Bytes that no machine runs: for the rows that only build.
    private static Script Opaque()
    {
        byte[] bytes = new byte[32];
        bytes[0] = 0xAA;
        return PlutusV3Script.Create(bytes);
    }

    // A policy the evaluator runs and accepts: for the rows that complete.
    private static Script Policy() => PlutusV3Script.Create(TestScripts.Wrap("(program 1.0.0 (lam ctx (con unit ())))"));

    private static TransactionBuilder Simple() => new TransactionBuilder().AddInput(Input(1, 0)).AddOutput(Output(4_000_000)).SetFee(200_000);

    private static CliSnapshotProvider Provider() => new(KoiosTests.Vectors.Value.Parameters(CliVectors.G1), [SlotNetworkConfigTests.Funds, SlotNetworkConfigTests.Collateral]);

    private static TxBuilder Builder() => new TxBuilder(Provider())
        .AddUnspentOutputs([SlotNetworkConfigTests.Funds]).ProvideCollateral([SlotNetworkConfigTests.Collateral]).SetChangeAddress(BlockfrostTests.Address);

    private static TransactionTemplateBuilder<int> Template() => TransactionTemplateBuilder.Create<int>(Provider())
        .SetChangeAddress(BlockfrostTests.Address)
        .AddOutput((options, _) =>
        {
            options.To = "change";
            options.Amount = Lovelace.Create(2_000_000);
        });

    // An output that holds the policy as a reference script, for the rows that name a script by its hash.
    private static ResolvedInput Holder() => new(Input(0x40, 0), new OutputBuilder(BlockfrostTests.Address, Lovelace.Create(20_000_000)).WithScriptRef(Policy()).Build());
}
