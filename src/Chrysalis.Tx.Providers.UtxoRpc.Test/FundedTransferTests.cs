using System.Text.Json;
using Chrysalis.Codec;
using Chrysalis.Codec.Types.Cardano.Core.Transaction;
using Chrysalis.Codec.Types;
using Chrysalis.Tx.Builders;
using Chrysalis.Tx.Extensions;
using Chrysalis.Tx.Models.Cbor;
using Chrysalis.Wallet.Models.Addresses;
using Chrysalis.Wallet.Models.Keys;
using Xunit;
using Xunit.Sdk;
using LedgerMetadata = Chrysalis.Codec.Types.Cardano.Core.Metadata;

namespace Chrysalis.Tx.Providers.UtxoRpcTests;

/// <summary>Spends only a fee on a guarded preprod self-transfer, never resubmitting.</summary>
/// <param name="output">Receives only the public transaction hash and fee.</param>
[Trait("Category", "Integration")]
[Collection("Live")]
public sealed class FundedTransferTests(ITestOutputHelper output)
{
    /// <summary>Builds, signs, submits once, waits and reads the payment and metadata back.</summary>
    /// <returns>A task bounded by ten minutes for confirmation and one minute for read-back.</returns>
    [LiveFact([LiveSettings.Endpoint, LiveSettings.Network, LiveSettings.Addresses, LiveSettings.WalletKeyFile])]
    public async Task ConfirmsOneSelfTransfer()
    {
        string hash = "not built";
        ulong fee = 0;
        string phase = "configuration";
        try
        {
            string wallet = Assert.Single(LiveSettings.WalletAddresses());
            using UtxoRpc provider = LiveSettings.CreateProvider();
            phase = "wallet read";
            List<ResolvedInput> utxos = await provider.GetUtxosAsync([wallet]);
            ResolvedInput? largest = null;
            foreach (ResolvedInput item in utxos)
            {
                if (item.Output.Amount.ToDictionary().Count == 0 && (largest is null || item.Output.Amount.Lovelace > largest.Output.Amount.Lovelace)) { largest = item; }
            }
            Assert.NotNull(largest);
            phase = "build";
            PostMaryTransaction unsigned = Assert.IsType<PostMaryTransaction>((await new TxBuilder(provider).AddInput(largest).PayLovelace(wallet, 2_000_000)
                .AddMetadata(674, MetadatumText.Create("UTxO RPC self-transfer")).SetChangeAddress(wallet).CompleteAsync(TestContext.Current.CancellationToken)).Value);
            hash = Convert.ToHexString(unsigned.Body.Hash.AsSpan());
            fee = unsigned.Body.Fee;
            Assert.True(fee <= 1_000_000, "The fee exceeds 1,000,000 lovelace.");
            byte[] self = Address.FromBech32(wallet).ToBytes();
            ulong? paymentIndex = null;
            ulong index = 0;
            foreach (TransactionOutput item in unsigned.Body.Outputs)
            {
                Assert.True(item.Address.Span.SequenceEqual(self), "An output pays another address.");
                if (item.Amount.Lovelace == 2_000_000 && item.Amount.ToDictionary().Count == 0) { paymentIndex ??= index; }
                index++;
            }
            _ = Assert.NotNull(paymentIndex);
            phase = "signing";
            Transaction signed;
            using (JsonDocument document = JsonDocument.Parse(await File.ReadAllTextAsync(LiveSettings.Require(LiveSettings.WalletKeyFile))))
            {
                PrivateKey key = new(Convert.FromHexString(document.RootElement.GetProperty("Key").GetString()!),
                    Convert.FromHexString(document.RootElement.GetProperty("Chaincode").GetString()!));
                signed = TransactionExtensions.Sign(unsigned, key);
            }
            output.WriteLine("{0}\t{1}", hash, fee);
            phase = "submission";
            Assert.Equal(hash, (await provider.SubmitTransactionAsync(signed)).ToString(), ignoreCase: true);
            phase = "confirmation";
            using CancellationTokenSource confirmation = new(TimeSpan.FromMinutes(10));
            await provider.WaitForConfirmationAsync(TxId.Parse(hash), confirmation.Token);
            phase = "read-back";
            using CancellationTokenSource readBack = new(TimeSpan.FromMinutes(1));
            while (true)
            {
                ResolvedInput? payment = await provider.GetUtxoByOutRefAsync(TxId.Parse(hash), paymentIndex.Value, readBack.Token);
                LedgerMetadata? metadata = await provider.GetTransactionMetadataAsync(TxId.Parse(hash), readBack.Token);
                if (payment is not null && metadata is { } observed)
                {
                    Assert.True(payment.Output.Address.Span.SequenceEqual(self), "The read-back address differs.");
                    Assert.Equal(2_000_000UL, payment.Output.Amount.Lovelace);
                    Assert.Equal("UTxO RPC self-transfer", Assert.IsType<MetadatumText>(observed.Value[674].Value).Value);
                    return;
                }
                await Task.Delay(TimeSpan.FromSeconds(2), readBack.Token);
            }
        }
        catch (XunitException) { throw; }
        catch (Exception)
        {
            // Do not retain an exception that could contain either key file's path or contents.
            throw new XunitException($"Self-transfer failed during {phase}; hash={hash}; fee={fee}. No resubmission.");
        }
    }
}
