using System.Text;
using Chrysalis.Codec;
using Chrysalis.Codec.Types;
using Chrysalis.Codec.Types.Cardano.Core.Certificates;
using Chrysalis.Codec.Types.Cardano.Core.Common;
using Chrysalis.Codec.Types.Cardano.Core.Governance;
using Chrysalis.Codec.Types.Cardano.Core.Protocol;
using Chrysalis.Codec.Types.Cardano.Core.Scripts;
using Chrysalis.Codec.Types.Cardano.Core.Transaction;
using Chrysalis.Tx.Extensions;
using Chrysalis.Tx.Fees;
using Chrysalis.Wallet.Models.Enums;
using WalletAddress = Chrysalis.Wallet.Models.Addresses.Address;

namespace Chrysalis.Tx.Builders;

/// <summary>
/// Pre-build validation for transaction builders.
/// Catches common errors before serialization.
/// </summary>
internal static class TransactionValidator
{
    private const int MaxAssetNameLength = 32;
    private const int MaxMetadatumLength = 64;
    private const int ByronHeaderType = 8; // the header's high nibble: no network id follows
    private const ulong PolicyIdLength = 28;
    private const ulong UnknownVersion = 11; // the evaluator's default, for parameters that name no protocol version

    // Ledger rules that need no chain state (cardano-ledger 95b369053f): an input that is also a reference input (Babbage Utxo.hs:214-229, Conway TxInfo.hs:502-512),
    // an asset name over 32 bytes (Mary Value.hs:130-139), a metadata text or bytes over 64 bytes (core Metadata.hs, validMetadatum), a stake pool target of 0 (Conway PParams.hs:936-955)
    // and a minor protocol version over 32 bits (BaseTypes.hs:212).
    // runsPlutusV3 is called only for an overlap at protocol version 11 or later, or when the parameters name no version.
    // network is the provider's, for WrongNetwork, and changeAddress the builder's, for WrongNetwork and WithoutPaymentPart.
    internal static IEnumerable<TransactionRuleException> Structure(TransactionBuilder builder, Func<bool> runsPlutusV3, NetworkType? network, string? changeAddress)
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
                yield return new(TransactionRule.InputAlsoReferenced, $"{text}a Plutus V3 or later script cannot run in such a transaction.");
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
        if (LongMetadata(builder) is { } metadata)
        {
            yield return metadata;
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
                else if (proposal.GovAction is HardForkInitiationAction fork && fork.ProtocolVersion.Minor > uint.MaxValue)
                {
                    yield return new(TransactionRule.ProtocolVersionMinorTooLarge,
                        $"Proposal {index} names protocol version {fork.ProtocolVersion.Major}.{fork.ProtocolVersion.Minor}; the minor version must fit in 32 bits.");
                }
                index++;
            }
        }

        if (WrongNetwork(builder, network, changeAddress) is { } wrongNetwork)
        {
            yield return wrongNetwork;
        }
        if (WithoutPaymentPart(builder, changeAddress) is { } stakeAddress)
        {
            yield return stakeAddress;
        }
        if (version >= 12 && WithoutDeposit(builder.CertificatesList) is { } undeposited)
        {
            yield return undeposited;
        }
        if (version >= 12 && ScriptAlsoInOutput(builder) is { } extraneous)
        {
            yield return extraneous;
        }
    }

    // The Dijkstra decoder refuses certificates 0 and 1, whose deposit the ledger took from its parameters (cardano-ledger 48bf9494a9, Dijkstra/TxCert.hs:241),
    // and from protocol version 12 the node reads the Conway form with it.
    internal static TransactionRuleException? WithoutDeposit(IReadOnlyList<Certificate>? certificates)
    {
        for (int i = 0; certificates is not null && i < certificates.Count; i++)
        {
            if (certificates[i] is StakeRegistration or StakeDeregistration)
            {
                return new(TransactionRule.CertificateWithoutDeposit,
                    $"Certificate {i} states no deposit; protocol version 12 refuses that: give the deposit to AddRegisterStake or AddDeregisterStake, or use RegCert or UnRegCert.");
            }
        }
        return null;
    }

    // From protocol version 12 the reference scripts of the transaction's own outputs, the collateral return included, count as provided (CIP-0172; cardano-ledger 48bf9494a9,
    // Dijkstra/Rules/Utxow.hs:285-289, Dijkstra/UTxO.hs:227-236), and a script of the witness set that one of them holds is extraneous (Babbage/Rules/Utxow.hs:213-221).
    internal static TransactionRuleException? ScriptAlsoInOutput(TransactionBuilder builder)
    {
        HashSet<ScriptHash> witnessed = [.. builder.PlutusScripts.Select(script => script.Hash()), .. (builder.NativeScripts ?? []).Select(script => script.Hash())];
        List<(TransactionOutput Output, string Name)> outputs = [.. builder.Outputs.Select((output, index) => (output, $"Output {index}"))];
        if (builder.CollateralReturn is { } returned)
        {
            outputs.Add((returned, "The collateral return"));
        }
        foreach ((TransactionOutput output, string name) in outputs)
        {
            if (output is PostAlonzoTransactionOutput { ScriptRef: { } reference } && reference.Deserialize<Script>().Hash() is var hash && witnessed.Contains(hash))
            {
                return new(TransactionRule.ScriptAlsoInOutput,
                    $"{name} holds script {hash} as its reference script, and so does the witness set; protocol version 12 refuses that: deploy the script in a transaction of its own, then use it by reference.");
            }
        }
        return null;
    }

    // Value size of every output and of the collateral return (Alonzo Utxo.hs:420-444), the signed size (Shelley Utxo.hs:567-584),
    // and the redeemers' units together (the ledger's ExUnitsTooBigUTxO). A limit the parameters do not hold is not checked.
    internal static IEnumerable<TransactionRuleException> Sizes(TransactionBuilder builder, ulong ledgerSize)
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
        if (builder.ProtocolParams?.MaxTransactionSize is { } maxTransaction && ledgerSize > maxTransaction)
        {
            yield return new(TransactionRule.TransactionTooLarge, $"The transaction is {ledgerSize} bytes with its signatures; the protocol allows {maxTransaction}.");
        }
        if (builder.ProtocolParams?.MaxTxExUnits is { } maxUnits)
        {
            (UInt128 memory, UInt128 steps) = TotalUnits(builder);
            if (memory > maxUnits.Mem || steps > maxUnits.Steps)
            {
                yield return new(TransactionRule.ExecutionUnitsTooLarge,
                    $"The redeemers need {memory} memory units and {steps} steps together; the protocol allows {maxUnits.Mem} and {maxUnits.Steps}.");
            }
        }
    }

    // The redeemers' units summed, the sum counted past 64 bits. A redeemer that still holds TxBuilder.PlaceholderExUnits, which a build without evaluation
    // writes for the caller to replace, is left out: the library marks such a redeemer by those units alone. Units a caller gave count.
    private static (UInt128 Memory, UInt128 Steps) TotalUnits(TransactionBuilder builder)
    {
        UInt128 memory = 0, steps = 0;
        foreach ((_, _, ulong mem, ulong step) in TransactionBuilderExtensions.RedeemerUnits(builder.Redeemers))
        {
            if (mem == TxBuilder.PlaceholderExUnits.Mem && step == TxBuilder.PlaceholderExUnits.Steps)
            {
                continue;
            }
            memory += mem;
            steps += step;
        }
        return (memory, steps);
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

    // An output's address must have a payment part, which a stake address does not: the ledger cannot read an output, the collateral return included, paid to one,
    // and no key or script could spend it. The change address is checked as an address, as WrongNetwork checks it. A Byron address has a payment part and goes on.
    private static TransactionRuleException? WithoutPaymentPart(TransactionBuilder builder, string? changeAddress)
    {
        for (int i = 0; i < builder.Outputs.Count; i++)
        {
            if (IsStakeAddress(builder.Outputs[i].Address.Span))
            {
                return Refusal($"Output {i}");
            }
        }
        if (builder.CollateralReturn is { } returned && IsStakeAddress(returned.Address.Span))
        {
            return Refusal("The collateral return");
        }
        return changeAddress is { } && IsStakeAddress(WalletAddress.FromBech32(changeAddress).BytesNoCopy) ? Refusal("The change address") : null;

        static TransactionRuleException Refusal(string what) =>
            new(TransactionRule.AddressWithoutPaymentPart, $"{what} is a stake address, which has no payment part; an output cannot be paid to it.");
    }

    // A stake address: the header's high nibble, which the wallet reads as the address type, is AddressType.Delegation (14) or ScriptDelegation (15).
    private static bool IsStakeAddress(ReadOnlySpan<byte> address) => address is [var header, ..] && (AddressType)(header >> 4) is AddressType.Delegation or AddressType.ScriptDelegation;

    // The network id in the header of an address or a reward account; a Byron address (header type 8) has none.
    private static int? NetworkOf(ReadOnlySpan<byte> address) => address is [var header, ..] && (header >> 4) != ByronHeaderType ? header & 0x0F : null;

    private static TransactionInput? SharedInput(TransactionBuilder builder) => SharedInput(builder.Inputs, builder.ReferenceInputs ?? []);

    // The first input that is also a reference input; EvaluateTx refuses it by the same rule.
    internal static TransactionInput? SharedInput(IEnumerable<TransactionInput> inputs, IEnumerable<TransactionInput> references)
    {
        foreach (TransactionInput input in inputs)
        {
            foreach (TransactionInput reference in references)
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

    // The first text or bytes over 64 bytes in the metadata, a text counted in UTF-8, in a list or a map too, its keys included.
    // A list of the items still to look at rather than recursion: metadata read from the chain can nest thousands of levels deep.
    private static TransactionRuleException? LongMetadata(TransactionBuilder builder)
    {
        foreach ((ulong label, TransactionMetadatum value) in builder.BuildAuxiliaryData()?.TransactionMetadata?.Value ?? [])
        {
            List<TransactionMetadatum> open = [value];
            while (open.Count > 0)
            {
                TransactionMetadatum metadatum = open[^1];
                open.RemoveAt(open.Count - 1);
                int length = metadatum switch
                {
                    MetadatumText text => Encoding.UTF8.GetByteCount(text.Value),
                    MetadatumBytes bytes => bytes.Value.Length,
                    _ => 0
                };
                if (length > MaxMetadatumLength)
                {
                    return new(TransactionRule.MetadatumTooLong, $"A text or bytes under metadata label {label} is {length} bytes; the ledger allows {MaxMetadatumLength}.");
                }
                if (metadatum is MetadatumList list)
                {
                    open.AddRange(list.Value);
                }
                else if (metadatum is MetadatumMap map)
                {
                    foreach ((TransactionMetadatum key, TransactionMetadatum item) in map.Value)
                    {
                        open.Add(key);
                        open.Add(item);
                    }
                }
            }
        }
        return null;
    }

    // The ledger's own encoding of a value (Mary Value.hs:354-362): a coin alone, or [coin, {policy: {name: quantity}}] with shortest integers.
    // It opens and closes a map of more than 23 entries with a byte each (Encoder.hs:433-443), so the size of a map counts for two bytes at most.
    // Arithmetic on the widths of the parts, never the bytes the value was read from, which may be longer.
    internal static ulong ValueSize(OutputValue value)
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
                bundles += DraftSize.Width(PolicyIdLength) + PolicyIdLength + Math.Min(DraftSize.Width(names), 2) + namesSize;
            }
        }
        return policies == 0 ? coin : 1 + coin + Math.Min(DraftSize.Width(policies), 2) + bundles;
    }
}
