using System.Buffers;
using Chrysalis.Codec.Serialization;
using Chrysalis.Codec.Types;
using Chrysalis.Codec.Types.Cardano.Core;
using Chrysalis.Codec.Types.Cardano.Core.Certificates;
using Chrysalis.Codec.Types.Cardano.Core.Transaction;
using Chrysalis.Network.Cbor.LocalTxSubmit;

namespace Chrysalis.Codec.Test;

public class CG1Tests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void WrongIdxIsRefusedAtWrite(bool create)
    {
        EraTx eraTx = new((int)Era.Conway, new CborEncodedValue(Convert.FromHexString("84A0A0F5F6")));
        _ = Assert.Throws<CborValidationException>(() => CborSerializer.Serialize(create ? SubmitTx.Create(1, eraTx) : new SubmitTx(1, eraTx)));
    }

    [Theory]
    [InlineData("ConwayTransactionBody", 5)]
    [InlineData("Transaction", 6)]
    [InlineData("TransactionBody", 5)]
    public void BodyWithoutFeeIsRefusedAtRead(string route, int offset)
    {
        CborDecodeException refused = Assert.Throws<CborDecodeException>(() => ReadWithoutFee(route));
        Assert.Equal("required field", refused.Expected);
        Assert.Equal(offset, refused.Offset);
        Assert.EndsWith(".Fee", refused.TypePath, StringComparison.Ordinal);
    }

    [Fact]
    public void WrongIndexIsRefusedAtCreateOfAListStruct()
    {
        Credential credential = Credential.Read(Convert.FromHexString("8200581C" + new string('0', 56)));
        _ = Assert.Throws<CborValidationException>(() => StakeRegistration.Create(1, credential));
    }

    [Fact]
    public void WrongIndexIsRefusedAtWriteOfAHeldListStruct()
    {
        StakeRegistration held = StakeRegistration.Read(Convert.FromHexString("82018200581C" + new string('0', 56)));
        _ = Assert.Throws<CborValidationException>(() => StakeRegistration.Write(new ArrayBufferWriter<byte>(), held));
    }

    [Fact]
    public void AClassUnionRefusesAnArrayThatEndsBeforeTheItemThatSeparatesItsCases() => _ = Assert.Throws<CborDecodeException>(() => ProbeResponse.Read(Convert.FromHexString("8102")));

    private static object ReadWithoutFee(string route) => route switch
    {
        "ConwayTransactionBody" => ConwayTransactionBody.Read(Convert.FromHexString("A200800180")),
        "Transaction" => Transaction.Read(Convert.FromHexString("84A200800180A0F5F6"), Era.Conway),
        _ => TransactionBody.Read(Convert.FromHexString("A200800180")),
    };
}
