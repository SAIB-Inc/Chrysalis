using Chrysalis.Codec.Types;
using Chrysalis.Codec.Types.Cardano.Core.Common;
using Chrysalis.Codec.Types.Cardano.Core.Protocol;
using Chrysalis.Codec.Types.Cardano.Core.Transaction;
using Chrysalis.Codec.Types.Cardano.Core.TransactionWitness;
using Chrysalis.Tx.Extensions;

namespace Chrysalis.Tx.Builders;

/// <summary>
/// Builds redeemers with deferred index computation.
/// Redeemers are stored untagged. When <see cref="TransactionBuilder"/> builds its redeemers from this set, each points at
/// its input's, policy's, reward account's or certificate's place in the body, in the ledger's order, and one whose item
/// the body lacks is left out; <see cref="Build()"/> on its own counts only the keys held here.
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

    /// <summary>
    /// Adds a spend redeemer for an input. Key is the transaction id and index, ordered by id bytes then index.
    /// </summary>
    public RedeemerBuilder AddSpend(InputBuilderResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        if (result.Requirements.RedeemerData is { } redeemer)
        {
            _spend[(result.Input.TransactionId, result.Input.Index)] = new UntaggedRedeemer(redeemer);
        }

        return this;
    }

    /// <summary>
    /// Adds a mint redeemer for a policy. Key is the policy id, ordered by its bytes.
    /// </summary>
    public RedeemerBuilder AddMint(PolicyId policy, PlutusData redeemer)
    {
        _mint[policy] = new UntaggedRedeemer(redeemer);
        return this;
    }

    /// <summary>
    /// Adds a reward withdrawal redeemer. Key is the reward address for ordering.
    /// </summary>
    public RedeemerBuilder AddReward(string rewardAddressHex, PlutusData redeemer)
    {
        ArgumentNullException.ThrowIfNull(rewardAddressHex);
        _reward[rewardAddressHex.ToUpperInvariant()] = new UntaggedRedeemer(redeemer);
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
        return this;
    }

    /// <summary>
    /// Updates execution units for a redeemer after script evaluation.
    /// <paramref name="index"/> counts only the redeemers of <paramref name="tag"/> held here, in the order of their keys
    /// (inputs by transaction id and index, policies and reward accounts by their bytes; certificates by position, skipping positions without one).
    /// It is not the ledger index an evaluator reports for a transaction <see cref="TransactionBuilder"/> built, which
    /// counts every input, policy, reward account or certificate of the body.
    /// </summary>
    public RedeemerBuilder UpdateExUnits(int tag, int index, ExUnits exUnits)
    {
        IEnumerable<UntaggedRedeemer> redeemers = tag switch
        {
            0 => _spend.Values,
            1 => _mint.Values,
            2 => _cert.OfType<UntaggedRedeemer>(),
            3 => _reward.Values,
            _ => []
        };

        UntaggedRedeemer? target = redeemers.ElementAtOrDefault(index);
        target?.SetExUnits(exUnits);
        return this;
    }

    /// <summary>
    /// Builds the final Redeemers with indices counted only among the keys held here, in sorted key order
    /// (certificates by position): inputs, policies and reward accounts without a redeemer are not counted.
    /// </summary>
    public Redeemers Build()
    {
        List<RedeemerEntry> entries = [];

        ulong idx = 0;
        foreach (UntaggedRedeemer redeemer in _spend.Values)
        {
            entries.Add(RedeemerEntry.Create(0, idx++, redeemer.Data, redeemer.ExUnits ?? DefaultExUnits()));
        }

        idx = 0;
        foreach (UntaggedRedeemer redeemer in _mint.Values)
        {
            entries.Add(RedeemerEntry.Create(1, idx++, redeemer.Data, redeemer.ExUnits ?? DefaultExUnits()));
        }

        idx = 0;
        foreach (UntaggedRedeemer redeemer in _reward.Values)
        {
            entries.Add(RedeemerEntry.Create(3, idx++, redeemer.Data, redeemer.ExUnits ?? DefaultExUnits()));
        }

        idx = 0;
        foreach (UntaggedRedeemer? redeemer in _cert)
        {
            if (redeemer is not null)
            {
                entries.Add(RedeemerEntry.Create(2, idx, redeemer.Data, redeemer.ExUnits ?? DefaultExUnits()));
            }

            idx++;
        }

        // Conway uses RedeemerMap {[tag, index] => [data, exunits]}
        Dictionary<RedeemerKey, RedeemerValue> map = [];
        foreach (RedeemerEntry entry in entries)
        {
            map[RedeemerKey.Create(entry.Tag, entry.Index)] = RedeemerValue.Create(entry.Data, entry.ExUnits);
        }
        return RedeemerMap.Create(CborMap<RedeemerKey, RedeemerValue>.Create(map));
    }

    /// <summary>
    /// Builds the redeemers for the body of <paramref name="builder"/>: each points at its item's place there, in the
    /// ledger's order, and one whose item the body lacks is left out. Null when none is left.
    /// </summary>
    internal Redeemers? Build(TransactionBuilder builder)
    {
        List<TransactionInput> inputs = [.. builder.Inputs.Order(TxBuilder.InputComparer)];
        Dictionary<string, int> policies = TxBuilder.RedeemerIndices(
            builder.Mint is { } minted ? minted.Value.Select(kv => kv.Key) : [], Comparer<PolicyId>.Default, static policy => policy.ToString());
        Dictionary<string, int> accounts = TxBuilder.RedeemerIndices(
            builder.CurrentWithdrawals is { } withdrawals ? withdrawals.Value.Select(kv => kv.Key.Value) : [],
            RewardAccountComparer.Instance, static account => Convert.ToHexString(account.Span));
        Dictionary<RedeemerKey, RedeemerValue> map = [];

        foreach (((TxId id, ulong index), UntaggedRedeemer redeemer) in _spend)
        {
            Add(0, inputs.BinarySearch(TransactionInput.Create(id, index), TxBuilder.InputComparer), redeemer);
        }

        foreach ((PolicyId policy, UntaggedRedeemer redeemer) in _mint)
        {
            Add(1, policies.GetValueOrDefault(policy.ToString(), -1), redeemer);
        }

        foreach ((string account, UntaggedRedeemer redeemer) in _reward)
        {
            Add(3, accounts.GetValueOrDefault(account, -1), redeemer);
        }

        for (int position = 0; position < Math.Min(_cert.Count, builder.CertificatesList?.Count ?? 0); position++)
        {
            Add(2, position, _cert[position]);
        }

        return map.Count > 0 ? RedeemerMap.Create(CborMap<RedeemerKey, RedeemerValue>.Create(map)) : null;

        void Add(int tag, int place, UntaggedRedeemer? redeemer)
        {
            if (place >= 0 && redeemer is not null)
            {
                map[RedeemerKey.Create(tag, (ulong)place)] = RedeemerValue.Create(redeemer.Data, redeemer.ExUnits ?? DefaultExUnits());
            }
        }
    }

    internal static ExUnits DefaultExUnits() => ExUnits.Create(0, 0);

    /// <summary>
    /// Untagged redeemer — stores data and optional execution units (set after evaluation).
    /// </summary>
    internal sealed class UntaggedRedeemer(PlutusData data)
    {
        public PlutusData Data { get; } = data;
        public ExUnits? ExUnits { get; private set; }

        public void SetExUnits(ExUnits units) => ExUnits = units;
    }
}
