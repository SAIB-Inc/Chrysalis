using Chrysalis.Codec.Serialization;
using Chrysalis.Codec.Types;
using Chrysalis.Codec.Types.Cardano.Core.Common;
using Chrysalis.Codec.Types.Cardano.Core.Transaction;
using Chrysalis.Tx.Builders;
using Xunit;

namespace Chrysalis.Tx.Test;

public class InputBuilderTests
{
    private static readonly byte[] FakeAddress = new byte[57];

    private static TransactionInput MakeInput(byte hashByte, ulong index)
    {
        byte[] hash = new byte[32];
        hash[0] = hashByte;
        return TransactionInput.Create(new TxId(hash), index);
    }

    private static AlonzoTransactionOutput MakeOutput(ulong lovelace) =>
        AlonzoTransactionOutput.Create(
            AddressBytes.Create(FakeAddress),
            Lovelace.Create(lovelace),
            null);

    [Fact]
    public void RedeemerDataDistinguishesAbsentValidAndDefault()
    {
        WitnessRequirements requirements = new();
        Assert.Null(requirements.RedeemerData);
        Assert.False(requirements.HasPlutusScripts);
        PlutusData redeemer = PlutusInt.Create(42);
        requirements.RedeemerData = redeemer;
        Assert.Equal(redeemer, Assert.NotNull(requirements.RedeemerData));
        Assert.True(requirements.HasPlutusScripts);
        requirements.RedeemerData = null;
        Assert.Null(requirements.RedeemerData);
        Assert.False(requirements.HasPlutusScripts);
        _ = Assert.Throws<CborValidationException>(() => { requirements.RedeemerData = default(PlutusData); });
    }

    [Fact]
    public void PaymentKeyInputHasNoWitnessRequirements()
    {
        InputBuilderResult result = new InputBuilder(MakeInput(0, 0), MakeOutput(5_000_000))
            .PaymentKey();

        Assert.Empty(result.Requirements.ScriptHashes);
        Assert.Empty(result.Requirements.ScriptWitnesses);
        Assert.Empty(result.Requirements.Datums);
        Assert.Null(result.Requirements.RedeemerData);
        Assert.False(result.Requirements.HasPlutusScripts);
    }

    [Fact]
    public void PlutusScriptRefInputTracksWitnessRequirements()
    {
        string scriptHash = "AABBCCDDAABBCCDDAABBCCDDAABBCCDDAABBCCDDAABBCCDDAABBCCDD";
        PlutusData redeemer = PlutusInt.Create(0);
        PlutusData datum = PlutusInt.Create(1);

        InputBuilderResult result = new InputBuilder(MakeInput(1, 0), MakeOutput(10_000_000))
            .PlutusScriptRef(ScriptHash.Parse(scriptHash), redeemer, datum, KeyHash.Parse("11223344000000000000000000000000000000000000000000000000"));

        Assert.Single(result.Requirements.ScriptRefHashes);
        Assert.Single(result.Requirements.Datums);
        _ = Assert.NotNull(result.Requirements.RedeemerData);
        Assert.Single(result.Requirements.RequiredSigners);
        Assert.True(result.Requirements.HasPlutusScripts);
    }

    [Fact]
    public void PlutusScriptRefInputTracksRefHash()
    {
        string scriptHash = "AABBCCDDAABBCCDDAABBCCDDAABBCCDDAABBCCDDAABBCCDDAABBCCDD";

        PlutusData redeemer = PlutusInt.Create(0);

        InputBuilderResult result = new InputBuilder(MakeInput(2, 0), MakeOutput(5_000_000))
            .PlutusScriptRef(ScriptHash.Parse(scriptHash), redeemer);

        Assert.Empty(result.Requirements.ScriptHashes);
        Assert.Single(result.Requirements.ScriptRefHashes);
        _ = Assert.NotNull(result.Requirements.RedeemerData);
    }
}
