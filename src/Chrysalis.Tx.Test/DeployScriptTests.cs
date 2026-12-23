using Chrysalis.Codec;
using Chrysalis.Codec.Types;
using Chrysalis.Codec.Types.Cardano.Core.Common;
using Chrysalis.Codec.Types.Cardano.Core.Scripts;
using Chrysalis.Codec.Types.Cardano.Core.Transaction;
using Chrysalis.Tx.Builders;
using Chrysalis.Tx.Models.Cbor;
using Chrysalis.Tx.Test.Cli;
using Xunit;

namespace Chrysalis.Tx.Test;

/// <summary>Checks the reference script output that TxBuilder.DeployScript adds.</summary>
public sealed class DeployScriptTests
{
    /// <summary>DeployScript without an address puts the script at a burn address on the change address's network.</summary>
    [Theory]
    [InlineData((byte)0x60)] // a testnet change address
    [InlineData((byte)0x61)] // a mainnet change address
    public async Task DefaultBurnAddressIsOnTheChangeAddressNetwork(byte header)
    {
        byte[] address = [header, .. new byte[28]];
        ResolvedInput funds = new(TransactionInput.Create(new TxId(new byte[32]), 0), PostAlonzoTransactionOutput.Create(new AddressBytes(address), Lovelace.Create(100_000_000)));

        PostMaryTransaction tx = Assert.IsType<PostMaryTransaction>((await new TxBuilder(new CliSnapshotProvider(CliVectors.Load(CliVectors.Root).Parameters(CliVectors.G1), [funds], header == 0x61 ? NetworkType.Mainnet : NetworkType.Preprod))
            .AddInput(funds)
            .SetChangeAddress(CliSnapshotProvider.Bech32(funds.Output))
            .DeployScript(PlutusV3Script.Create(new byte[32]))
            .CompleteAsync(TestContext.Current.CancellationToken)).Value);

        TransactionOutput deployed = Assert.Single(tx.Body.Outputs, output => output.ScriptRef is not null);
        Assert.Equal(header, deployed.Address.Span[0]);
    }
}
