using BenchmarkDotNet.Attributes;
using Chrysalis.Codec;
using Chrysalis.Codec.Serialization;
using Chrysalis.Codec.Types;
using Chrysalis.Codec.Types.Cardano.Core.Common;
using Chrysalis.Codec.Types.Cardano.Core.Protocol;
using Chrysalis.Codec.Types.Cardano.Core.Transaction;
using Chrysalis.Network.Cbor.LocalStateQuery;
using Chrysalis.Tx.Builders;
using Chrysalis.Tx.Extensions;
using Chrysalis.Tx.Models.Cbor;
using Chrysalis.Wallet;
using Chrysalis.Wallet.Models.Keys;

namespace Chrysalis.Benchmarks;

/// <summary>Shows what it costs to build a payment of ada, balance its fee and change, and sign it with a wallet.</summary>
[MemoryDiagnoser]
public class TransactionBenchmarks
{
    private readonly ProtocolParams parameters = CborSerializer.Deserialize<CurrentProtocolParamsResponse>(Fixtures.Read("fixtures/protocol-parameters.cbor")).ProtocolParams;
    private readonly HdWallet wallet;
    private readonly string sender;
    private readonly string recipient;
    private readonly ResolvedInput funds;
    private readonly Transaction payment;

    public TransactionBenchmarks()
    {
        Mnemonic mnemonic = Mnemonic.Generate();
        wallet = HdWallet.FromMnemonic(mnemonic, NetworkType.Preview);
        sender = wallet.Address.ToBech32();
        recipient = HdWallet.FromMnemonic(mnemonic, NetworkType.Preview, addressIndex: 1).Address.ToBech32();
        funds = new(TransactionInput.Create(new TxId(new byte[32]), 0), PostAlonzoTransactionOutput.Create(AddressBytes.Create(wallet.Address.ToBytes()), Lovelace.Create(100_000_000)));
        payment = BuildAndBalancePayment();
    }

    [Benchmark] public Transaction BuildPayment() => Draft().Build();

    [Benchmark] public Transaction BuildAndBalancePayment() => Draft().CalculateFee([], changeAddress: sender, resolvedInputs: [funds]).Build();

    [Benchmark] public Transaction SignPayment() => payment.Sign(wallet);

    private TransactionBuilder Draft() => TransactionBuilder.Create(parameters)
        .AddInput(funds.Outref)
        .AddOutput(new OutputBuilder(recipient, Lovelace.Create(5_000_000)));
}
