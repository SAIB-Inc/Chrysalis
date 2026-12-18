using Chrysalis.Codec.Serialization;
using Chrysalis.Codec.Types.Cardano.Core;
using Chrysalis.Codec.Types.Cardano.Core.Common;
using Chrysalis.Codec.Types.Cardano.Core.Scripts;
using Chrysalis.Codec.Types.Cardano.Core.Transaction;
using Chrysalis.Tx.Extensions;
using Chrysalis.Wallet.Models.Keys;
using Xunit;

namespace Chrysalis.Tx.Test;

/// <summary>
/// What the Tx arms do with the Dijkstra cases (C6, D5): an arm that only reads a member the case has is real; one that would build, sign or submit refuses.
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
        Script three = PlutusV3Script.Create(3, Convert.FromHexString(ScriptPayload));
        Script appliedFour = four.ApplyParameters(parameter);
        Assert.Equal("PlutusV4Script", appliedFour.Value!.GetType().Name);
        Assert.Equal(three.ApplyParameters(parameter).Bytes().ToArray(), appliedFour.Bytes().ToArray());
    }

    [Fact]
    public void SigningADijkstraTransactionIsRefused()
    {
        Transaction transaction = Transaction.Read(Convert.FromHexString("83" + "A300D901028001800200" + "A0F6"), Era.Dijkstra);
        PrivateKey key = new(new byte[32], new byte[32]);
        InvalidOperationException error = Assert.Throws<InvalidOperationException>(() => transaction.Sign(key));
        Assert.StartsWith("Transaction type not supported: ", error.Message, StringComparison.Ordinal);
        Assert.Contains("Dijkstra", error.Message, StringComparison.Ordinal);
    }
}
