using System.Globalization;
using System.Text.Json;
using Chrysalis.Codec;
using Chrysalis.Codec.Extensions.Cardano.Core.Common;
using Chrysalis.Codec.Extensions.Cardano.Core.Transaction;
using Chrysalis.Codec.Serialization;
using Chrysalis.Codec.Types;
using Chrysalis.Codec.Types.Cardano.Core;
using Chrysalis.Codec.Types.Cardano.Core.Common;
using Chrysalis.Codec.Types.Cardano.Core.Protocol;
using Chrysalis.Codec.Types.Cardano.Core.Transaction;
using Chrysalis.Tx.Builders;
using Chrysalis.Tx.Models.Cbor;
using Chrysalis.Tx.Test;
using Chrysalis.Wallet.Models.Keys;
using Xunit;
using Env = Chrysalis.IntegrationTests.IntegrationEnvironment;

namespace Chrysalis.IntegrationTests;

/// <summary>Item 26 of the release-candidate gate: TxBuilder balances as node-backed cardano-cli does (plan 5.4). Only numbers, flags and words leave the guest.</summary>
public sealed class CliBalanceRcTests
{
    private const ulong Payment = 2_000_000;
    private const int KeyWitnesses = 1;

    /// <summary>Compares fee and change of the builder and of cardano-cli on three exact inputs, around the change's four-byte width.</summary>
    [IntegrationFact([Env.Socket, Env.Magic, Env.Cli, Env.NodeVersion, Env.Output, Env.WalletFile, Env.WalletAddress, Env.FundedOptIn, Env.CollateralTxIn])]
    [Trait("Category", "Integration")]
    public async Task TheBuilderBalancesAsCardanoCliDoes()
    {
        using CancellationTokenSource deadline = new(TimeSpan.FromMinutes(3));
        await FundedIntegrationTests.WithWalletKeyAsync(RunAsync, deadline.Token);
    }

    private static async Task RunAsync(PrivateKey key, CancellationToken cancellationToken)
    {
        await using DevnetChain chain = await DevnetChain.OpenAsync(key, "balance", cancellationToken);
        ProtocolParams pp = chain.Parameters;
        // The fee has five bytes at every size in reach, so the only width boundary is the change at 2^32 lovelace; dry builds give the fee at each width.
        ulong narrow = (await Build(chain, Input(chain, Payment + 3_000_000_000 + 1_000_000), cancellationToken)).Body.Fee;
        ulong wide = (await Build(chain, Input(chain, Payment + (1UL << 32) + 10_000_000), cancellationToken)).Body.Fee;
        (string Row, ulong Change, ulong Fee)[] rows = [("b1", 3_000_000_000, narrow), ("b2", (1UL << 32) + 1000, wide), ("b3", (1UL << 32) - 1, narrow)];
        PostMaryTransaction setup = await chain.BuildAsync(1, t => rows.Aggregate(t, (builder, output) => builder.PayLovelace(chain.Address, Payment + output.Change + output.Fee)), cancellationToken);
        _ = await chain.AcceptAsync(1, setup, fromFunds: true, cancellationToken);
        await chain.WaitForAsync(1, DevnetChain.Output(setup, DevnetChain.IndexOfLovelace(setup, Payment + rows[2].Change + rows[2].Fee)).Outref, cancellationToken);
        chain.Facts.Set("fee_a", pp.MinFeeA!.Value);
        chain.Facts.Set("fee_b", pp.MinFeeB!.Value);
        chain.Facts.Set("utxo_cost_per_byte", pp.AdaPerUTxOByte!.Value);
        chain.Facts.Set("protocol_major", pp.ProtocolVersion!.Value.Major);
        chain.Facts.Set("protocol_minor", pp.ProtocolVersion!.Value.SequenceNumber);
        chain.Facts.Set("node_version", Env.Required(Env.NodeVersion).Split('.').Select(part => int.Parse(part, CultureInfo.InvariantCulture)));
        chain.Facts.Set("cli_version", OracleCli.SourceForNode(Env.Required(Env.NodeVersion)).GetProperty("version").GetString()!.Split('.').Select(part => int.Parse(part, CultureInfo.InvariantCulture)));
        string parameterFile = chain.TempFile("parameters.json");
        await File.WriteAllTextAsync(parameterFile, chain.ParametersJson.GetRawText(), cancellationToken);
        for (int row = 0; row < rows.Length; row++)
        {
            int step = 2 + row;
            (string name, ulong change, ulong fee) = rows[row];
            ulong lovelace = Payment + change + fee;
            ResolvedInput input = DevnetChain.Output(setup, DevnetChain.IndexOfLovelace(setup, lovelace));
            PostMaryTransaction built = await Build(chain, input, cancellationToken);
            // The cli's build prices one key witness more than its --witness-override says (D1, D2: override 0 gives the one-witness fee, 1 the two-witness fee, 2 the three-witness fee), so the oracle is told one less than the signed transaction's count; the plain build's fee stays a fact.
            ulong plainFee = (await CliBuildAsync(chain, step, name + "_plain", input, null, cancellationToken)).Transaction.Body.Fee;
            (PostMaryTransaction cli, byte[] cliBytes) = await CliBuildAsync(chain, step, name, input, KeyWitnesses - 1, cancellationToken);
            ulong builderFee = built.Body.Fee, cliFee = cli.Body.Fee, builderChange = Change(built), cliChange = Change(cli);
            chain.Facts.Set(name + "_input_lovelace", lovelace);
            chain.Facts.Set(name + "_input_index", input.Outref.Index);
            chain.Facts.Set(name + "_inputs", built.Body.Inputs.Count());
            chain.Facts.Set(name + "_outputs", built.Body.Outputs.Count());
            chain.Facts.Set(name + "_key_witnesses", KeyWitnesses);
            chain.Facts.Set(name + "_builder_fee", builderFee);
            chain.Facts.Set(name + "_builder_change", builderChange);
            chain.Facts.Set(name + "_cli_fee", cliFee);
            chain.Facts.Set(name + "_cli_plain_fee", plainFee);
            chain.Facts.Set(name + "_cli_change", cliChange);
            chain.Facts.Set(name + "_relation", builderFee == cliFee ? FactWord.Equal : builderFee < cliFee ? FactWord.BuilderLower : FactWord.BuilderHigher);
            chain.Facts.Write();
            ulong builderQuote = await DescribeAsync(chain, step, name + "_builder", CborSerializer.Serialize(built), parameterFile, cancellationToken);
            _ = await DescribeAsync(chain, step, name + "_cli", cliBytes, parameterFile, cancellationToken);
            chain.Require(step, built.Body.Outputs.Count() == 2 && cli.Body.Outputs.Count() == 2 && builderChange == change);
            if (name != "b3")
            {
                // The control: where the width does not matter, the two agree.
                chain.Require(step, builderFee == cliFee && builderChange == cliChange);
                continue;
            }
            chain.Require(step, builderQuote == builderFee);
            chain.Require(step, builderFee <= cliFee && builderChange + builderFee == cliChange + cliFee && (cliFee - builderFee is 0 || cliFee - builderFee == 4 * pp.MinFeeA!.Value));
            _ = await chain.AcceptAsync(step, built, fromFunds: false, cancellationToken);
            await chain.WaitForAsync(step, DevnetChain.Output(built, DevnetChain.IndexOfLovelace(built, builderChange)).Outref, cancellationToken);
        }
        chain.Finish();
    }

    // The cli's minimum fee for a transaction at one and at two witnesses (RC1-D1: the builder prices one, the cli's plain build two). Numbers only; the file stays in the temp folder.
    private static async Task<ulong> DescribeAsync(DevnetChain chain, int step, string label, byte[] bytes, string parameterFile, CancellationToken cancellationToken)
    {
        string file = await chain.WriteEnvelopeAsync(label + ".tx", bytes, cancellationToken);
        ulong[] quotes = new ulong[2];
        for (int witnesses = 1; witnesses <= quotes.Length; witnesses++)
        {
            string count = witnesses.ToString(CultureInfo.InvariantCulture);
            (int exit, string quote) = await chain.RunCliAsync("min_fee_" + label + "_w" + count,
                ["latest", "transaction", "calculate-min-fee", "--tx-body-file", file, "--protocol-params-file", parameterFile, "--witness-count", count, "--output-text"], cancellationToken);
            chain.Require(step, exit == 0);
            quotes[witnesses - 1] = ulong.Parse(quote.Split(' ', StringSplitOptions.RemoveEmptyEntries)[0], CultureInfo.InvariantCulture);
            chain.Facts.Set(label + "_min_fee_w" + count, quotes[witnesses - 1]);
        }
        return quotes[0];
    }

    // cardano-cli transaction build for the row's input and the 2 ADA output; witnesses null keeps the cli's own count.
    private static async Task<(PostMaryTransaction Transaction, byte[] Bytes)> CliBuildAsync(DevnetChain chain, int step, string label, ResolvedInput input, int? witnesses, CancellationToken cancellationToken)
    {
        string body = chain.TempFile(label + ".body");
        string[] witnessFlags = witnesses is { } count ? ["--witness-override", count.ToString(CultureInfo.InvariantCulture)] : [];
        (int exit, _) = await chain.RunCliAsync("build_" + label,
            ["latest", "transaction", "build", "--tx-in", Convert.ToHexStringLower(input.Outref.TransactionId.AsSpan()) + "#" + input.Outref.Index.ToString(CultureInfo.InvariantCulture),
                "--tx-out", chain.Address + "+" + Payment.ToString(CultureInfo.InvariantCulture), "--change-address", chain.Address,
                "--socket-path", Env.Required(Env.Socket), "--testnet-magic", Env.NetworkMagic.ToString(CultureInfo.InvariantCulture), "--out-file", body, .. witnessFlags], cancellationToken);
        chain.Require(step, exit == 0);
        using JsonDocument envelope = JsonDocument.Parse(await File.ReadAllTextAsync(body, cancellationToken));
        byte[] bytes = Convert.FromHexString(envelope.RootElement.GetProperty("cborHex").GetString()!);
        return (Assert.IsType<PostMaryTransaction>(Transaction.Read(bytes, Era.Conway).Value), bytes);
    }

    // The input is a throw-away output of the wallet's address for a dry build, or the real output of the set-up transaction.
    private static ResolvedInput Input(DevnetChain chain, ulong lovelace) =>
        new(TransactionInput.Create(new TxId(new byte[32]), 0), PostAlonzoTransactionOutput.Create(new Address(chain.AddressBytes), Lovelace.Create(lovelace)));

    private static Task<PostMaryTransaction> Build(DevnetChain chain, ResolvedInput input, CancellationToken cancellationToken) =>
        new TxBuilder(new CliSnapshotProvider(chain.Parameters, [input])).AddInput(input).PayLovelace(chain.Address, Payment).SetChangeAddress(chain.Address).Complete().WaitAsync(cancellationToken);

    // Both transactions pay the 2 ADA output and return the rest as the one other output.
    private static ulong Change(PostMaryTransaction transaction) => transaction.Body.Outputs.Single(output => output.Amount().Lovelace() != Payment).Amount().Lovelace();
}
