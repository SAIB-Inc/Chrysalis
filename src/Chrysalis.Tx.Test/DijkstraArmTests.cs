using Chrysalis.Codec;
using Chrysalis.Codec.Serialization;
using Chrysalis.Codec.Types.Cardano.Core;
using Chrysalis.Codec.Types.Cardano.Core.Common;
using Chrysalis.Codec.Types.Cardano.Core.Protocol;
using Chrysalis.Codec.Types.Cardano.Core.Scripts;
using Chrysalis.Codec.Types.Cardano.Core.Transaction;
using Chrysalis.Codec.Types.Cardano.Core.TransactionWitness;
using Chrysalis.Tx.Extensions;
using Chrysalis.Tx.Fees;
using Chrysalis.Wallet.Models.Keys;
using Xunit;

namespace Chrysalis.Tx.Test;

/// <summary>
/// What the Tx arms do with the Dijkstra cases: an arm that reads or signs a plain transaction is real; one that would need its sub-transactions or script guards refuses.
/// The script is LE's <c>alwaysSucceeds 3</c> as Plutus V4 (the bytes of the ledger's golden transaction); the transaction is LG's no-flag submitted form.
/// </summary>
public class DijkstraArmTests
{
    private const string ScriptHex = "8204484701000022220011";
    private const string ScriptPayload = "4701000022220011";

    [Fact]
    public void PlutusVFourScriptHasVersionFourAndItsBytes()
    {
        Script script = CborSerializer.Deserialize<Script>(Convert.FromHexString(ScriptHex));
        Assert.Equal(4, script.Version());
        Assert.Equal(Convert.FromHexString(ScriptPayload), script.Bytes().ToArray());
    }

    // Applying a parameter to a V4 script gives the bytes it gives for the same program as a V3 script, wrapped in the same case.
    [Fact]
    public void ApplyingAParameterToPlutusVFourGivesWhatVersionThreeGives()
    {
        PlutusData parameter = CborSerializer.Deserialize<PlutusData>(Convert.FromHexString("01"));
        Script four = CborSerializer.Deserialize<Script>(Convert.FromHexString(ScriptHex));
        Script three = PlutusV3Script.Create(Convert.FromHexString(ScriptPayload));
        Script appliedFour = four.ApplyParameters(parameter);
        Assert.Equal("PlutusV4Script", appliedFour.Value!.GetType().Name);
        Assert.Equal(three.ApplyParameters(parameter).Bytes().ToArray(), appliedFour.Bytes().ToArray());
    }

    // The transfer a node accepted on DijkstraNet: the witness that signed its Conway form signs both Dijkstra forms, whose body is the same (dijkstra.cddl:12-24, the forms without and with the validity flag).
    [Theory]
    [InlineData("83", "F6")]
    [InlineData("84", "F5F6")]
    public void AWitnessOfTheConwayFormSignsBothDijkstraForms(string head, string tail)
    {
        Transaction accepted = Transaction.Read(DijkstraNet.Accepted(), Era.Conway);
        string body = Convert.ToHexString(accepted.Body.Raw.Span);
        Transaction unsigned = Transaction.Read(Convert.FromHexString(head + body + "A0" + tail), Era.Dijkstra);
        Transaction signed = unsigned.AddWitnesses(accepted.Witnesses.VKeyWitnesses!.Value);
        Assert.Equal(head + body + Convert.ToHexString(accepted.Witnesses.Raw.Span) + tail, Convert.ToHexString(signed.ToCbor()));
        PrivateKey key = new([.. Enumerable.Repeat((byte)1, 32)], new byte[32]);
        Assert.Equal(Hex(accepted.CreateWitness(key)), Hex(unsigned.CreateWitness(key)));
        Assert.Equal(Hex(accepted.CreateWitness(key)), Hex(Assert.Single(unsigned.Sign(key).Witnesses.VKeyWitnesses!.Value)));
    }

    // LG's V4 script at witness key 8 (dijkstra.cddl:869-880) is kept when signing rebuilds the witness set, and MinFee quotes for one more key the fee of the signed transaction.
    [Fact]
    public async Task SigningKeepsTheV4Scripts()
    {
        Transaction transaction = Transaction.Read(Convert.FromHexString("83" + "A300D901028001800200" + "A108D9010281" + "48" + ScriptPayload + "F6"), Era.Dijkstra);
        Transaction signed = transaction.Sign(new PrivateKey(new byte[32], new byte[32]));
        Assert.Equal(ScriptPayload, Convert.ToHexString(Assert.Single(signed.Witnesses.PlutusV4Scripts!.Value).Span));
        ProtocolParams pp = await DijkstraNet.Parameters();
        Assert.Equal(FeeEngine.MinFee(signed, pp), FeeEngine.MinFee(transaction, pp, extraVKeyWitnesses: 1));
    }

    private static string Hex(VKeyWitness witness) => Convert.ToHexString(CborSerializer.Serialize(witness));
}
