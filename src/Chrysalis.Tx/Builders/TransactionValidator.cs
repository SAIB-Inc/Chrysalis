using Chrysalis.Codec;
using Chrysalis.Codec.Types;
using Chrysalis.Codec.Types.Cardano.Core.Certificates;
using Chrysalis.Codec.Types.Cardano.Core.Common;
using Chrysalis.Codec.Types.Cardano.Core.Governance;
using Chrysalis.Codec.Types.Cardano.Core.Protocol;
using Chrysalis.Codec.Types.Cardano.Core.Transaction;
using Chrysalis.Tx.Extensions;
using Chrysalis.Tx.Fees;
using WalletAddress = Chrysalis.Wallet.Models.Addresses.Address;

namespace Chrysalis.Tx.Builders;

/// <summary>
/// Pre-build validation for transaction builders.
/// Catches common errors before serialization.
/// </summary>
public static class TransactionValidator
{
    private const int MaxAssetNameLength = 32;
    private const int ByronHeaderType = 8; // the header's high nibble: no network id follows
    private const ulong PolicyIdLength = 28;
    private const ulong UnknownVersion = 11; // the evaluator's default, for parameters that name no protocol version

    /// <summary>
    /// Validates the current state of the transaction builder and returns any issues found, the rules of <see cref="TransactionRuleException"/> among them.
    /// It sees only the Plutus scripts of the witness set (so not a V3 script supplied by reference) and does not know the signed size (so it reports no transaction size).
    /// It knows no provider, so it holds the addresses only to the body's network id (or to each other when there is none): <see cref="TransactionRule.WrongNetwork"/> is reported once, for the first address that disagrees.
    /// </summary>
    internal static List<string> Validate(TransactionBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);

        List<string> issues = [];

        CheckDuplicateInputs(builder, issues);
        CheckOutputsMinAda(builder, issues);
        CheckCollateralForScripts(builder, issues);
        CheckFeeSet(builder, issues);
        if (builder.Inputs.Count == 0)
        {
            issues.Add("Transaction has no inputs");
        }
        issues.AddRange(Structure(builder, () => (builder.Redeemers is { } || builder.RedeemerSet.HasRedeemers) && builder.PlutusScripts.Any(script => script.Version() == 3))
            .Select(finding => finding.Message));
        issues.AddRange(Sizes(builder, null).Select(finding => finding.Message));

        return issues;
    }

    // Ledger rules that need no chain state (cardano-ledger 95b369053f): an input that is also a reference input (Babbage Utxo.hs:214-229, Conway TxInfo.hs:502-512),
    // an asset name over 32 bytes (Mary Value.hs:130-139), a stake pool target of 0 (Conway PParams.hs:936-955) and a minor protocol version over 32 bits (BaseTypes.hs:212).
    // runsPlutusV3 is called only for an overlap at protocol version 11 or later, or when the parameters name no version.
    // network is the provider's and changeAddress the builder's, for WrongNetwork; Validate has neither.
    internal static IEnumerable<TransactionRuleException> Structure(TransactionBuilder builder, Func<bool> runsPlutusV3, NetworkType? network = null, string? changeAddress = null)
    {
        ulong? version = builder.ProtocolParams?.ProtocolVersion?.Major;
        if (SharedInput(builder) is { } shared)
        {
            string text = $"Input {shared.TransactionId}#{shared.Index} is also a reference input; ";
            if (version is 9 or 10)
            {
                yield return new(TransactionRule.InputAlsoReferenced, $"{text}protocol version {version} refuses that.");
            }
            else if (version is null or >= 11 && runsPlutusV3())
            {
                yield return new(TransactionRule.InputAlsoReferenced, $"{text}a Plutus V3 script cannot run in such a transaction.");
            }
        }

        if (LongName(builder.Mint) is { } minted)
        {
            yield return minted;
        }
        foreach (TransactionOutput output in builder.Outputs)
        {
            if (LongName(output.Amount) is { } held)
            {
                yield return held;
            }
        }
        if (builder.CollateralReturn is { } returned && LongName(returned.Amount) is { } kept)
        {
            yield return kept;
        }

        if (builder.ProposalProcedures is { } proposals)
        {
            int index = 0;
            foreach (ProposalProcedure proposal in (IEnumerable<ProposalProcedure>)proposals) // the struct enumerator cannot live across a yield
            {
                if (proposal.GovAction is ParameterChangeAction change && version is null or >= 11 && StakePoolTarget(change.ProtocolParamUpdate) == 0)
                {
                    yield return new(TransactionRule.StakePoolTargetZero, $"Proposal {index} sets the stake pool target to 0; protocol version {version ?? UnknownVersion} refuses that.");
                }
                else if (proposal.GovAction is HardForkInitiationAction fork && fork.ProtocolVersion.SequenceNumber > uint.MaxValue)
                {
                    yield return new(TransactionRule.ProtocolVersionMinorTooLarge,
                        $"Proposal {index} names protocol version {fork.ProtocolVersion.Major}.{fork.ProtocolVersion.SequenceNumber}; the minor version must fit in 32 bits.");
                }
                index++;
            }
        }

        if (WrongNetwork(builder, network, changeAddress) is { } wrongNetwork)
        {
            yield return wrongNetwork;
        }
    }

    // Value size of every output and of the collateral return (Alonzo Utxo.hs:420-444), and the signed size when it is known (Shelley Utxo.hs:567-584).
    // A limit the parameters do not hold is not checked.
    internal static IEnumerable<TransactionRuleException> Sizes(TransactionBuilder builder, ulong? ledgerSize)
    {
        if (builder.ProtocolParams?.MaxValueSize is { } maxValue)
        {
            for (int i = 0; i < builder.Outputs.Count; i++)
            {
                if (ValueSize(builder.Outputs[i].Amount) is var size && size > maxValue)
                {
                    yield return new(TransactionRule.OutputValueTooLarge, $"Output {i} carries a value of {size} bytes; the protocol allows {maxValue}.");
                }
            }
            if (builder.CollateralReturn is { } returned && ValueSize(returned.Amount) is var returnedSize && returnedSize > maxValue)
            {
                yield return new(TransactionRule.OutputValueTooLarge, $"The collateral return carries a value of {returnedSize} bytes; the protocol allows {maxValue}.");
            }
        }
        if (ledgerSize is { } signed && builder.ProtocolParams?.MaxTransactionSize is { } maxTransaction && signed > maxTransaction)
        {
            yield return new(TransactionRule.TransactionTooLarge, $"The transaction is {signed} bytes with its signatures; the protocol allows {maxTransaction}.");
        }
    }

    // The ledger's WrongNetwork and WrongNetworkWithdrawal: the first address of the transaction on a network other than the provider's (id 1 for Mainnet, 0 for Testnet, Preview and Preprod).
    // With no provider, or one of a network the library does not know, the body's network id is the one to match, else the first address found. A Byron address names no network.
    private static TransactionRuleException? WrongNetwork(TransactionBuilder builder, NetworkType? network, string? changeAddress)
    {
        int? expected = network switch
        {
            NetworkType.Mainnet => 1,
            NetworkType.Testnet or NetworkType.Preview or NetworkType.Preprod => 0,
            NetworkType.Unknown or _ => null
        };
        bool provided = expected is not null;
        if (builder.NetworkId is { } named && Differs(named))
        {
            return Refusal("The body's network id", named);
        }
        for (int i = 0; i < builder.Outputs.Count; i++)
        {
            if (NetworkOf(builder.Outputs[i].Address.Span) is { } paid && Differs(paid))
            {
                return Refusal($"Output {i}", paid);
            }
        }
        if (builder.CollateralReturn is { } returned && NetworkOf(returned.Address.Span) is { } kept && Differs(kept))
        {
            return Refusal("The collateral return", kept);
        }
        if (builder.CurrentWithdrawals is { } withdrawals)
        {
            foreach ((RewardAccount account, _) in withdrawals.Value)
            {
                if (NetworkOf(account.Value.Span) is { } drawn && Differs(drawn))
                {
                    return Refusal($"Withdrawal account {Convert.ToHexStringLower(account.Value.Span)}", drawn);
                }
            }
        }
        // The change output does not exist yet, so its address is checked as an address.
        return changeAddress is { } && NetworkOf(WalletAddress.FromBech32(changeAddress).BytesNoCopy) is { } change && Differs(change) ? Refusal("The change address", change) : null;

        bool Differs(int found) => found != (expected ??= found);

        TransactionRuleException Refusal(string what, int found)
        {
            string basis = provided ? $"the provider ({network})" : builder.NetworkId is null ? "the first address" : "the body's network id";
            return new(TransactionRule.WrongNetwork, $"{what} names network {found}, not network {expected} of {basis}.");
        }
    }

    // The network id in the header of an address or a reward account; a Byron address (header type 8) has none.
    private static int? NetworkOf(ReadOnlySpan<byte> address) => address is [var header, ..] && (header >> 4) != ByronHeaderType ? header & 0x0F : null;

    private static TransactionInput? SharedInput(TransactionBuilder builder)
    {
        foreach (TransactionInput input in builder.Inputs)
        {
            foreach (TransactionInput reference in builder.ReferenceInputs ?? [])
            {
                if (TxBuilder.InputComparer.Compare(input, reference) == 0)
                {
                    return input;
                }
            }
        }
        return null;
    }

    private static ulong? StakePoolTarget(ProtocolParamUpdate update) => update switch
    {
        ConwayProtocolParamUpdate conway => conway.NOpt,
        BabbageProtocolParamUpdate babbage => babbage.NOpt,
        DijkstraProtocolParamUpdate dijkstra => dijkstra.NOpt,
        _ => null
    };

    // The first asset name over 32 bytes in a mint or in a value.
    private static TransactionRuleException? LongName(MultiAssetMint? mint)
    {
        if (mint is not { } minted)
        {
            return null;
        }
        foreach ((PolicyId policy, TokenBundleMint bundle) in minted.Value)
        {
            foreach ((ReadOnlyMemory<byte> name, _) in bundle.Value)
            {
                if (name.Length > MaxAssetNameLength)
                {
                    return TooLong(policy, name);
                }
            }
        }
        return null;
    }

    private static TransactionRuleException? LongName(OutputValue value)
    {
        if (value is not LovelaceWithMultiAsset assets)
        {
            return null;
        }
        foreach ((PolicyId policy, TokenBundleOutput bundle) in assets.MultiAsset.Value)
        {
            foreach ((ReadOnlyMemory<byte> name, _) in bundle.Value)
            {
                if (name.Length > MaxAssetNameLength)
                {
                    return TooLong(policy, name);
                }
            }
        }
        return null;
    }

    private static TransactionRuleException TooLong(PolicyId policy, ReadOnlyMemory<byte> name) => new(TransactionRule.AssetNameTooLong,
        $"Asset name {Convert.ToHexStringLower(name.Span)} of policy {policy} is {name.Length} bytes; the ledger allows {MaxAssetNameLength}.");

    // The ledger's own encoding of a value (Mary Value.hs:354-362): a coin alone, or [coin, {policy: {name: quantity}}] with definite lengths and shortest integers.
    // Arithmetic on the widths of the parts, never the bytes the value was read from, which may be longer.
    private static ulong ValueSize(OutputValue value)
    {
        ulong coin = DraftSize.Width(value.Lovelace);
        ulong policies = 0, bundles = 0;
        if (value is LovelaceWithMultiAsset assets)
        {
            foreach ((_, TokenBundleOutput bundle) in assets.MultiAsset.Value)
            {
                ulong names = 0, namesSize = 0;
                foreach ((ReadOnlyMemory<byte> name, ulong quantity) in bundle.Value)
                {
                    names++;
                    namesSize += DraftSize.Width((ulong)name.Length) + (ulong)name.Length + DraftSize.Width(quantity);
                }
                policies++;
                bundles += DraftSize.Width(PolicyIdLength) + PolicyIdLength + DraftSize.Width(names) + namesSize;
            }
        }
        return policies == 0 ? coin : 1 + coin + DraftSize.Width(policies) + bundles;
    }

    private static void CheckDuplicateInputs(TransactionBuilder builder, List<string> issues)
    {
        SortedSet<TransactionInput> seen = [with(TxBuilder.InputComparer)];
        foreach (TransactionInput input in builder.Inputs)
        {
            if (!seen.Add(input))
            {
                issues.Add($"Duplicate input: {Convert.ToHexString(input.TransactionId.AsSpan())}#{input.Index}");
            }
        }
    }

    private static void CheckOutputsMinAda(TransactionBuilder builder, List<string> issues)
    {
        if (builder.ProtocolParams?.AdaPerUTxOByte is null)
        {
            return;
        }

        ulong adaPerByte = (ulong)builder.ProtocolParams.AdaPerUTxOByte;
        for (int i = 0; i < builder.Outputs.Count; i++)
        {
            ulong minLovelace = FeeEngine.MinLovelace(builder.Outputs[i], adaPerByte);
            ulong actualLovelace = builder.Outputs[i].Amount.Lovelace;

            if (actualLovelace < minLovelace)
            {
                issues.Add($"Output [{i}] has {actualLovelace} lovelace but minimum is {minLovelace}");
            }
        }
    }

    private static void CheckCollateralForScripts(TransactionBuilder builder, List<string> issues)
    {
        bool hasScripts = builder.Redeemers is { } || builder.RedeemerSet.HasRedeemers;
        bool hasCollateral = builder.Collateral is not null && builder.Collateral.Count > 0;

        if (hasScripts && !hasCollateral)
        {
            issues.Add("Transaction uses scripts but no collateral inputs are provided");
        }
    }

    private static void CheckFeeSet(TransactionBuilder builder, List<string> issues)
    {
        if (builder.Fee == 0)
        {
            issues.Add("Fee is not set (still 0)");
        }
    }
}
