using Chrysalis.Codec.Serialization;
using Chrysalis.Codec.Types;
using Chrysalis.Codec.Types.Cardano.Core.Common;
using Chrysalis.Codec.Types.Cardano.Core.Protocol;
using Chrysalis.Codec.Types.Cardano.Core.Transaction;
using Chrysalis.Codec.Types.Cardano.Core.TransactionWitness;
using Chrysalis.Tx.Extensions;
using Chrysalis.Tx.Models;

namespace Chrysalis.Tx.Builders;

/// <summary>
/// Builds redeemers with deferred index computation.
/// Redeemers are stored untagged. When <see cref="TransactionBuilder"/> builds its redeemers from this set, each points at
/// its input's, policy's, reward account's or certificate's place in the body, in the ledger's order, and one whose item
/// the body lacks is left out.
/// </summary>
public sealed class RedeemerBuilder
{
    private readonly SortedDictionary<(TxId, ulong), UntaggedRedeemer> _spend = [];
    private readonly SortedDictionary<PolicyId, UntaggedRedeemer> _mint = [];
    private readonly SortedDictionary<string, UntaggedRedeemer> _reward = [with(StringComparer.Ordinal)];
    private readonly List<UntaggedRedeemer?> _cert = [];

    /// <summary>
    /// Returns true if any redeemers have been added.
    /// </summary>
    public bool HasRedeemers => _spend.Count > 0 || _mint.Count > 0 || _reward.Count > 0 || _cert.Count > 0;

    // How many redeemers were stored here: a builder that built its redeemers from this set builds them again once the count moves.
    internal int Stored { get; private set; }

    /// <summary>
    /// Adds a spend redeemer for an input. Key is the transaction id and index, ordered by id bytes then index.
    /// </summary>
    public RedeemerBuilder AddSpend(InputBuilderResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        if (result.Requirements.RedeemerData is { } redeemer)
        {
            _spend[(result.Input.TransactionId, result.Input.Index)] = new UntaggedRedeemer(redeemer);
            Stored++;
        }

        return this;
    }

    /// <summary>
    /// Adds a mint redeemer for a policy. Key is the policy id, ordered by its bytes. The ledger runs a policy once, so a later redeemer for the same policy replaces the earlier one.
    /// </summary>
    public RedeemerBuilder AddMint(PolicyId policy, PlutusData redeemer)
    {
        _mint[policy] = new UntaggedRedeemer(redeemer);
        Stored++;
        return this;
    }

    /// <summary>
    /// Adds a reward withdrawal redeemer for the reward account given as 29 bytes in hex, as <see cref="TransactionBuilder.AddWithdrawal(string, ulong)"/>
    /// takes it: text that is not hex throws <see cref="FormatException"/>, and hex of another length <see cref="ArgumentException"/>.
    /// </summary>
    public RedeemerBuilder AddReward(string rewardAddressHex, PlutusData redeemer)
    {
        ArgumentNullException.ThrowIfNull(rewardAddressHex);
        _ = TransactionBuilder.Account(Convert.FromHexString(rewardAddressHex));
        _reward[rewardAddressHex.ToUpperInvariant()] = new UntaggedRedeemer(redeemer);
        Stored++;
        return this;
    }

    /// <summary>
    /// Adds a certificate redeemer at the given position.
    /// </summary>
    public RedeemerBuilder AddCert(int position, PlutusData redeemer)
    {
        while (_cert.Count <= position)
        {
            _cert.Add(null);
        }

        _cert[position] = new UntaggedRedeemer(redeemer);
        Stored++;
        return this;
    }

    /// <summary>
    /// Builds the redeemers for the body of <paramref name="builder"/>: each points at its item's place there, in the
    /// ledger's order, and one whose item the body lacks is left out. Each carries the units kept for it, or else the default units. Null when none is left.
    /// </summary>
    internal Redeemers? Build(TransactionBuilder builder)
    {
        Dictionary<RedeemerKey, RedeemerValue> map = [];
        foreach ((int tag, int place, UntaggedRedeemer redeemer) in Placed(builder))
        {
            map[RedeemerKey.Create(tag, (ulong)place)] = RedeemerValue.Create(redeemer.Data, redeemer.Units ?? DefaultExUnits());
        }

        return map.Count > 0 ? RedeemerMap.Create(CborMap<RedeemerKey, RedeemerValue>.Create(map)) : null;
    }

    /// <summary>
    /// Keeps on each redeemer held here the units that <paramref name="written"/>, built for the body of <paramref name="builder"/> as it stands,
    /// gives its place, when the data there is its own: its purpose, script and data did not change. Every other redeemer in the body loses its units.
    /// </summary>
    internal void Keep(TransactionBuilder builder, Redeemers written)
    {
        Dictionary<(int, ulong), RedeemerValue> measured = [];
        if (written is RedeemerMap map)
        {
            foreach ((RedeemerKey key, RedeemerValue value) in map.Value)
            {
                measured[(key.Tag, key.Index)] = value;
            }
        }

        foreach ((int tag, int place, UntaggedRedeemer redeemer) in Placed(builder))
        {
            redeemer.Units = measured.TryGetValue((tag, (ulong)place), out RedeemerValue value)
                && CborSerializer.SerializeToMemory(value.Data).Span.SequenceEqual(CborSerializer.SerializeToMemory(redeemer.Data).Span)
                ? value.ExUnits : null;
        }
    }

    // Each redeemer held here, with its tag and its item's place in the body of the builder as it stands, in the ledger's order; one whose item the body lacks is left out.
    private IEnumerable<(int Tag, int Place, UntaggedRedeemer Redeemer)> Placed(TransactionBuilder builder)
    {
        List<TransactionInput> inputs = [.. builder.Inputs.Order(TxBuilder.InputComparer)];
        Dictionary<string, int> policies = TxBuilder.RedeemerIndices(
            builder.Mint is { } minted ? minted.Value.Select(kv => kv.Key) : [], Comparer<PolicyId>.Default, static policy => policy.ToString());
        Dictionary<string, int> accounts = TxBuilder.RedeemerIndices(
            builder.CurrentWithdrawals is { } withdrawals ? withdrawals.Value.Select(kv => kv.Key.Value) : [],
            RewardAccountComparer.Instance, static account => Convert.ToHexString(account.Span));

        foreach (((TxId id, ulong index), UntaggedRedeemer redeemer) in _spend)
        {
            if (inputs.BinarySearch(TransactionInput.Create(id, index), TxBuilder.InputComparer) is int place and >= 0)
            {
                yield return ((int)RedeemerTag.Spend, place, redeemer);
            }
        }

        foreach ((PolicyId policy, UntaggedRedeemer redeemer) in _mint)
        {
            if (policies.GetValueOrDefault(policy.ToString(), -1) is int place and >= 0)
            {
                yield return ((int)RedeemerTag.Mint, place, redeemer);
            }
        }

        foreach ((string account, UntaggedRedeemer redeemer) in _reward)
        {
            if (accounts.GetValueOrDefault(account, -1) is int place and >= 0)
            {
                yield return ((int)RedeemerTag.Reward, place, redeemer);
            }
        }

        for (int position = 0; position < Math.Min(_cert.Count, builder.CertificatesList?.Count ?? 0); position++)
        {
            if (_cert[position] is { } redeemer)
            {
                yield return ((int)RedeemerTag.Cert, position, redeemer);
            }
        }
    }

    internal static ExUnits DefaultExUnits() => ExUnits.Create(0, 0);

    /// <summary>
    /// Untagged redeemer — stores its data, and the units measured for it while its purpose and data stay; without them it is built with the default units.
    /// </summary>
    internal sealed class UntaggedRedeemer(PlutusData data)
    {
        public PlutusData Data { get; } = data;
        public ExUnits? Units { get; set; }
    }
}
