using Chrysalis.Codec.Serialization;
using Chrysalis.Codec.Types;
using Chrysalis.Codec.Types.Cardano.Core;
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
    [InlineData("ConwayTransactionBody")]
    [InlineData("Transaction")]
    [InlineData("TransactionBody")]
    public void BodyWithoutFeeIsRefusedAtRead(string route)
    {
        CborDecodeException refused = Assert.Throws<CborDecodeException>(() => ReadWithoutFee(route));
        Assert.Equal("required field", refused.Expected);
        Assert.EndsWith(".Fee", refused.TypePath, StringComparison.Ordinal);
    }

    private static object ReadWithoutFee(string route) => route switch
    {
        "ConwayTransactionBody" => ConwayTransactionBody.Read(Convert.FromHexString("A200800180")),
        "Transaction" => Transaction.Read(Convert.FromHexString("84A200800180A0F5F6"), Era.Conway),
        _ => TransactionBody.Read(Convert.FromHexString("A200800180")),
    };
}
