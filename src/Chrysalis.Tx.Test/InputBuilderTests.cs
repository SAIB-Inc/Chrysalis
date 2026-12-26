using Chrysalis.Codec;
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

    private static PostAlonzoTransactionOutput MakeOutput(DatumOption datum) =>
        PostAlonzoTransactionOutput.Create(AddressBytes.Create(FakeAddress), Lovelace.Create(5_000_000), datum);

    // The ledger refuses a datum in the witness set that no spent input's datum hash and no output's asks for
    // (cardano-ledger ee2f709102d1, eras/alonzo/impl/src/Cardano/Ledger/Alonzo/Rules/Utxow.hs:231-246, NotAllowedSupplementalDatums, run by Babbage's UTXOW).
    [Fact]
    public void ADatumGivenForAnInlineDatumUtxoIsRefused()
    {
        PlutusData datum = PlutusInt.Create(42);
        InputBuilder builder = new(MakeInput(3, 0), MakeOutput(InlineDatumOption.From(datum)));
        ScriptHash scriptHash = ScriptHash.Parse("AABBCCDDAABBCCDDAABBCCDDAABBCCDDAABBCCDDAABBCCDDAABBCCDD");

        Assert.Equal("datum", Assert.Throws<ArgumentException>(() => builder.PlutusScript(TestScripts.ValidityRange, PlutusInt.Create(0), datum)).ParamName);
        Assert.Equal("datum", Assert.Throws<ArgumentException>(() => builder.PlutusScriptRef(scriptHash, PlutusInt.Create(0), datum)).ParamName);
    }

    // The same rule asks for the datum of a spent datum-hash UTxO (MissingRequiredDatums); the hash is the Blake2b-256 of 18 2A, the datum 42's CBOR.
    [Fact]
    public void ADatumGivenForADatumHashUtxoStandsInTheWitnessSet()
    {
        PlutusData datum = PlutusInt.Create(42);
        InputBuilder builder = new(MakeInput(4, 0), MakeOutput(DatumHashOption.Create(DatumHash.Parse("9e1199a988ba72ffd6e9c269cadb3b53b5f360ff99f112d9b2ee30c4d74ad88b"))));
        ScriptHash scriptHash = ScriptHash.Parse("AABBCCDDAABBCCDDAABBCCDDAABBCCDDAABBCCDDAABBCCDDAABBCCDD");

        Assert.Equal(datum, Assert.Single(builder.PlutusScript(TestScripts.ValidityRange, PlutusInt.Create(0), datum).Requirements.Datums));
        Assert.Equal(datum, Assert.Single(builder.PlutusScriptRef(scriptHash, PlutusInt.Create(0), datum).Requirements.Datums));
    }

    [Fact]
    public void RedeemerDataDistinguishesAbsentValidAndDefault()
    {
        WitnessRequirements requirements = new();
        Assert.Null(requirements.RedeemerData);
        PlutusData redeemer = PlutusInt.Create(42);
        requirements.RedeemerData = redeemer;
        Assert.Equal(redeemer, Assert.NotNull(requirements.RedeemerData));
        requirements.RedeemerData = null;
        Assert.Null(requirements.RedeemerData);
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
