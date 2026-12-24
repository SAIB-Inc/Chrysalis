using Chrysalis.Codec.Serialization;
using Chrysalis.Codec.Types;
using Chrysalis.Codec.Types.Cardano.Core.Common;
using Chrysalis.Codec.Types.Cardano.Core.Transaction;
using Chrysalis.Plutus.Types;
using Chrysalis.Tx.Builders;
using Chrysalis.Tx.Extensions;
using Chrysalis.Tx.Models.Cbor;
using Xunit;
using OutputReference = Chrysalis.Codec.Types.Plutus.OutputReference;
using OutputReferenceV3 = Chrysalis.Codec.Types.Plutus.OutputReferenceV3;
using PlutusTransactionId = Chrysalis.Codec.Types.Plutus.TransactionId;

namespace Chrysalis.Tx.Test;

public sealed class OutputReferenceTests
{
    private static readonly byte[] Id = [.. Enumerable.Range(1, 32).Select(static number => (byte)number)];
    private static readonly string IdHex = Convert.ToHexString(Id);
    private static readonly byte[] PayAddress = [0x60, .. new byte[28]];

    // The VM writes data as the node's serialiseData does, so two values that are the same data give the same hex, whether they were built or read.
    [Theory]
    [InlineData(0UL, "00")]
    [InlineData(7UL, "07")]
    [InlineData(300UL, "19012C")]
    public void AV3OutputReferenceIsTheReferenceTheV3ContextHolds(ulong index, string indexHex)
    {
        (TransactionBuilder builder, ResolvedInput input) = Spend(index);
        UplcData context = ScriptContextBuilder.BuildTxInfoV3(builder.BuildBody(), builder.BuildWitnessSet(), [input], null);
        byte[] written = CborSerializer.Serialize(new OutputReferenceV3(Id, index));

        string expected = "D8799F5820" + IdHex + indexHex + "FF";
        Assert.Equal(expected, Convert.ToHexString(SpentReference(context).ToCbor()));
        Assert.Equal(expected, Convert.ToHexString(UplcData.FromCbor(written).ToCbor()));
        Assert.Equal(expected, Convert.ToHexString(written));
        OutputReferenceV3 read = OutputReferenceV3.Read(written);
        Assert.Equal(Id, read.TransactionId.ToArray());
        Assert.Equal(index, read.Index);
    }

    [Theory]
    [InlineData(1, 0UL, "00")]
    [InlineData(1, 7UL, "07")]
    [InlineData(2, 7UL, "07")]
    [InlineData(2, 300UL, "19012C")]
    public void AnOutputReferenceOfV1AndV2IsTheReferenceTheirContextsHold(int language, ulong index, string indexHex)
    {
        (TransactionBuilder builder, ResolvedInput input) = Spend(index);
        UplcData context = ScriptContextBuilder.BuildLegacyTxInfo(language, builder.BuildBody(), builder.BuildWitnessSet(), [], null,
            [(input.Outref, input.Output)], null, [], [], []);
        byte[] written = CborSerializer.Serialize(new OutputReference(new PlutusTransactionId(Id), index));

        string expected = "D8799FD8799F5820" + IdHex + "FF" + indexHex + "FF";
        Assert.Equal(expected, Convert.ToHexString(SpentReference(context).ToCbor()));
        Assert.Equal(expected, Convert.ToHexString(UplcData.FromCbor(written).ToCbor()));
        Assert.Equal(expected, Convert.ToHexString(written));
    }

    // The first input of a transaction view: a constructor of the reference and the output it resolves to.
    private static UplcData SpentReference(UplcData view)
    {
        UplcDataConstr info = Assert.IsType<UplcDataConstr>(view);
        UplcDataList inputs = Assert.IsType<UplcDataList>(info.Fields[0]);
        return Assert.IsType<UplcDataConstr>(Assert.Single(inputs.Values)).Fields[0];
    }

    private static (TransactionBuilder Builder, ResolvedInput Input) Spend(ulong index)
    {
        ResolvedInput input = new(TransactionInput.Create(new TxId(Id), index),
            PostAlonzoTransactionOutput.Create(new AddressBytes(PayAddress), Lovelace.Create(5_000_000)));
        TransactionBuilder builder = new TransactionBuilder().AddInput(input.Outref)
            .AddOutput(new OutputBuilder(PayAddress, Lovelace.Create(4_800_000))).SetFee(200_000);
        return (builder, input);
    }
}
