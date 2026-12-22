// Contains code adapted from Aiken (Apache-2.0); changed for Chrysalis. See THIRD-PARTY-NOTICES.md.
using System.Collections.Immutable;
using System.Globalization;
using System.Numerics;
using System.Runtime.InteropServices;
using Chrysalis.Codec;
using Chrysalis.Codec.Serialization;
using Chrysalis.Codec.Types;
using Chrysalis.Codec.Types.Cardano.Core.Byron;
using Chrysalis.Codec.Types.Cardano.Core.Certificates;
using Chrysalis.Codec.Types.Cardano.Core.Common;
using Chrysalis.Codec.Types.Cardano.Core.Governance;
using Chrysalis.Codec.Types.Cardano.Core.Protocol;
using Chrysalis.Codec.Types.Cardano.Core.Transaction;
using Chrysalis.Codec.Types.Cardano.Core.TransactionWitness;
using Chrysalis.Tx.Builders;
using Chrysalis.Tx.Models;
using Chrysalis.Tx.Models.Cbor;
using Chrysalis.Tx.Providers;
using Chrysalis.Wallet.Utils;
using SAIB.Cbor.Serialization;
using VmPlutusData = Chrysalis.Plutus.Types.PlutusData;
using VmConstr = Chrysalis.Plutus.Types.PlutusDataConstr;
using VmMap = Chrysalis.Plutus.Types.PlutusDataMap;
using VmList = Chrysalis.Plutus.Types.PlutusDataList;
using VmInt = Chrysalis.Plutus.Types.PlutusDataInteger;
using VmBytes = Chrysalis.Plutus.Types.PlutusDataByteString;
using CodecPlutusData = Chrysalis.Codec.Types.Cardano.Core.Common.PlutusData;

namespace Chrysalis.Tx.Extensions;

/// <summary>
/// Builds Plutus V1, V2 and V3 script contexts as VM PlutusData from Codec transaction types.
/// The V3 translation is a port of Aiken/uplc script_context.rs + to_plutus_data.rs.
/// </summary>
public static class ScriptContextBuilder
{
    private const string ByronAddressNotSupported = "A Byron address cannot be translated to a Plutus address.";

    // ────────────────────── VM PlutusData Helpers ──────────────────────

    private static VmConstr Constr(long tag, params VmPlutusData[] fields) => new(new BigInteger(tag), [.. fields]);

    private static VmConstr Constr(long tag, ImmutableArray<VmPlutusData> fields) => new(new BigInteger(tag), fields);

    private static VmConstr EmptyConstr(long tag) => new(new BigInteger(tag), []);

    private static VmList List(IEnumerable<VmPlutusData> items)
    {
        ImmutableArray<VmPlutusData> arr = [.. items];
        return new VmList(arr, IsDefinite: arr.IsEmpty);
    }

    private static VmList EmptyList() => new([], IsDefinite: true);

    private static VmMap Map(IEnumerable<(VmPlutusData Key, VmPlutusData Value)> entries) => new([.. entries]);

    private static VmMap EmptyMap() => new([]);

    private static VmInt Int(long value) => new(new BigInteger(value));

    private static VmInt Int(ulong value) => new(new BigInteger(value));

    private static VmBytes Bytes(ReadOnlyMemory<byte> value) => new(value);

    // A typed id owns its bytes, so a Plutus byte string over it needs its own array: one copy per id.
    private static VmBytes CopyBytes(ReadOnlySpan<byte> value) => new(value.ToArray());

    private static VmBytes EmptyBytes() => new(ReadOnlyMemory<byte>.Empty);

    private static VmConstr OptionSome(VmPlutusData value) => Constr(0, value);

    private static VmConstr OptionNone() => EmptyConstr(1);

    private static VmConstr BoolData(bool value) => EmptyConstr(value ? 1 : 0);

    // ────────────────────── Address Parsing ──────────────────────

    /// <summary>
    /// Converts a raw Cardano address to VM PlutusData.
    /// Shelley addresses: Constr 0 [payment_credential, staking_credential]
    /// </summary>
    private static VmConstr AddressToPlutusData(ReadOnlyMemory<byte> addressBytes)
    {
        ReadOnlySpan<byte> addr = addressBytes.Span;
        if (addr.Length == 0)
        {
            return EmptyConstr(0);
        }

        byte header = addr[0];
        int addressType = (header >> 4) & 0x0F;

        // Shelley addresses (types 0-7)
        if (addressType <= 7)
        {
            // Payment credential: bytes 1..29
            bool isScriptPayment = (addressType & 0x01) != 0;
            byte[] paymentHash = addr.Slice(1, 28).ToArray();
            VmPlutusData paymentCredential = isScriptPayment
                ? Constr(1, Bytes(paymentHash))  // ScriptHash
                : Constr(0, Bytes(paymentHash)); // PubKeyHash

            // Staking credential
            VmPlutusData stakingCredential;
            if (addr.Length > 29)
            {
                bool isScriptStake = (addressType & 0x02) != 0;
                // Check for pointer addresses (types 4, 5)
                if (addressType is 4 or 5)
                {
                    // Pointer address — decode variable-length integers
                    int offset = 29;
                    ulong slot = DecodeVariableLength(addr, ref offset);
                    ulong txIdx = DecodeVariableLength(addr, ref offset);
                    ulong certIdx = DecodeVariableLength(addr, ref offset);
                    stakingCredential = OptionSome(Constr(1, Int(slot), Int(txIdx), Int(certIdx)));
                }
                else
                {
                    byte[] stakeHash = addr.Slice(29, 28).ToArray();
                    VmPlutusData stakeCredential = isScriptStake
                        ? Constr(1, Bytes(stakeHash))
                        : Constr(0, Bytes(stakeHash));
                    stakingCredential = OptionSome(Constr(0, stakeCredential));
                }
            }
            else
            {
                // Enterprise address (types 6, 7) — no staking part
                stakingCredential = OptionNone();
            }

            return Constr(0, paymentCredential, stakingCredential);
        }

        // Reward/stake address (types 14, 15 → header bytes 0xE0/0xE1/0xF0/0xF1)
        if (addressType is 14 or 15)
        {
            bool isScript = (header & 0x10) != 0;
            byte[] hash = addr.Slice(1, 28).ToArray();
            VmPlutusData credential = isScript
                ? Constr(1, Bytes(hash))
                : Constr(0, Bytes(hash));
            return Constr(0, credential);
        }

        throw new NotSupportedException(ByronAddressNotSupported);
    }

    private static ulong DecodeVariableLength(ReadOnlySpan<byte> data, ref int offset)
    {
        ulong result = 0;
        byte b;
        do
        {
            b = data[offset++];
            result = (result << 7) | (uint)(b & 0x7F);
        } while ((b & 0x80) != 0);
        return result;
    }

    /// <summary>
    /// Extracts the payment credential hash from a raw address.
    /// Returns null for non-Shelley addresses.
    /// </summary>
    private static byte[]? GetPaymentScriptHash(ReadOnlyMemory<byte> addressBytes)
    {
        ReadOnlySpan<byte> addr = addressBytes.Span;
        if (addr.Length < 29)
        {
            return null;
        }

        byte header = addr[0];
        int addressType = (header >> 4) & 0x0F;

        // Only script payment credentials
        return addressType <= 7 && (addressType & 0x01) != 0 ? addr.Slice(1, 28).ToArray() : null;
    }

    // ────────────────────── Value Conversion ──────────────────────

    private static VmMap Ada(ulong coin) => Map([(EmptyBytes(), Map([(EmptyBytes(), Int(coin))]))]);

    /// <summary>
    /// Converts Codec Value to VM PlutusData (Map format for Plutus).
    /// Value = Map&lt;PolicyId, Map&lt;AssetName, Quantity&gt;&gt;
    /// </summary>
    private static VmMap ValueToPlutusData(OutputValue value)
    {
        VmMap ada = Ada(value.Lovelace);
        if (value is not LovelaceWithMultiAsset multiAsset || multiAsset.MultiAsset.Value.IsEmpty)
        {
            return ada;
        }

        List<(VmPlutusData Key, VmPlutusData Value)> entries = [.. ada.Entries];
        foreach ((PolicyId policyId, TokenBundleOutput bundle) in
            multiAsset.MultiAsset.Value.OrderBy(kv => kv.Key))
        {
            List<(VmPlutusData Key, VmPlutusData Value)> assetEntries = [];
            foreach ((ReadOnlyMemory<byte> assetName, ulong amount) in
                bundle.Value.OrderBy(kv => kv.Key, ByteMemoryComparer.Instance))
            {
                assetEntries.Add((Bytes(assetName), Int(amount)));
            }
            entries.Add((CopyBytes(policyId.AsSpan()), Map(assetEntries)));
        }

        return Map(entries);
    }

    /// <summary>
    /// Converts Codec mint Value to VM PlutusData (signed quantities).
    /// </summary>
    private static VmMap MintToPlutusData(MultiAssetMint? mint)
    {
        if (mint is not { } m || m.Value.IsEmpty)
        {
            return EmptyMap();
        }

        List<(VmPlutusData Key, VmPlutusData Value)> entries = [];

        foreach ((PolicyId policyId, TokenBundleMint bundle) in
            m.Value.OrderBy(kv => kv.Key))
        {
            List<(VmPlutusData Key, VmPlutusData Value)> assetEntries = [];
            foreach ((ReadOnlyMemory<byte> assetName, long amount) in
                bundle.Value.OrderBy(kv => kv.Key, ByteMemoryComparer.Instance))
            {
                assetEntries.Add((Bytes(assetName), Int(amount)));
            }
            entries.Add((CopyBytes(policyId.AsSpan()), Map(assetEntries)));
        }

        return Map(entries);
    }

    // ────────────────────── Output Conversion ──────────────────────

    /// <summary>
    /// Converts a Codec TransactionOutput to VM PlutusData (V3 format).
    /// TxOut = Constr 0 [address, value, datum_option, script_ref_option]
    /// </summary>
    private static VmConstr OutputToPlutusData(TransactionOutput output) => output switch
    {
        PostAlonzoTransactionOutput postAlonzo => Constr(0,
            AddressToPlutusData(postAlonzo.Address.Value),
            ValueToPlutusData(postAlonzo.Amount),
            DatumOptionToPlutusData(postAlonzo.Datum),
            ScriptRefToPlutusData(postAlonzo.ScriptRef)
        ),
        AlonzoTransactionOutput alonzo => Constr(0,
            AddressToPlutusData(alonzo.Address.Value),
            ValueToPlutusData(alonzo.Amount),
            alonzo.DatumHash is { } datumHash
                ? Constr(1, CopyBytes(datumHash.AsSpan()))  // OutputDatumHash
                : EmptyConstr(0),  // NoOutputDatum
            OptionNone()  // No script ref in Alonzo
        ),
        ByronTxOut => throw new NotSupportedException(ByronAddressNotSupported),
        null => throw CborUnionWire.Uninitialized(nameof(TransactionOutput))
    };

    /// <summary>
    /// DatumOption: NoOutputDatum = Constr 0 [] | OutputDatumHash = Constr 1 [hash] | OutputDatum = Constr 2 [data]
    /// </summary>
    private static VmConstr DatumOptionToPlutusData(DatumOption? datum) => datum is { } option
        ? option switch
        {
            DatumHashOption dh => Constr(1, CopyBytes(dh.DatumHash.AsSpan())),
            InlineDatumOption inline => Constr(2, Plutus.Cbor.CborReader.DecodePlutusData(inline.Data.GetValue())),
            null => throw CborUnionWire.Uninitialized(nameof(DatumOption))
        }
        : EmptyConstr(0);

    private static VmConstr ScriptRefToPlutusData(CborEncodedValue? scriptRef) =>
        scriptRef is { } encoded && ReadScriptReference(encoded) is { } script
            ? OptionSome(Bytes(ScriptExtensions.HashPrefixed(script.Language, script.Payload)))
            : OptionNone();

    internal static (int Language, byte[] Payload)? ReadScriptReference(CborEncodedValue encoded)
    {
        CborReader reader = new(encoded.Value.Span);
        if (!reader.DataAvailable || (reader.Buffer[0] >> 5) != 4)
        {
            return null;
        }

        reader.ReadBeginArray();
        int length = reader.ReadSize();
        if (length is not (2 or -1) || !reader.DataAvailable || (reader.Buffer[0] >> 5) != 0)
        {
            return null;
        }
        ulong language = reader.ReadUInt64();
        if (language > 3 || !reader.DataAvailable || reader.Buffer[0] == 0xff)
        {
            return null;
        }

        byte[] payload;
        if (language == 0)
        {
            // The native hash uses the original encoded inner item, not the envelope or its break.
            ReadOnlySpan<byte> item = reader.Buffer;
            reader.SkipDataItem();
            payload = item[..(item.Length - reader.Buffer.Length)].ToArray();
        }
        else
        {
            payload = reader.ReadByteStringToArray();
        }

        bool complete = length == -1 ? reader.Buffer.Length == 1 && reader.Buffer[0] == 0xff : !reader.DataAvailable;
        return complete ? ((int)language, payload) : null;
    }

    // ────────────────────── Input Conversion ──────────────────────

    /// <summary>
    /// TransactionInput to VM PlutusData.
    /// TxOutRef = Constr 0 [tx_id, index]
    /// </summary>
    private static VmConstr TxOutRefToPlutusData(TransactionInput input) => Constr(0, CopyBytes(input.TransactionId.AsSpan()), Int(input.Index));

    /// <summary>
    /// TxInInfo = Constr 0 [out_ref, resolved_output]
    /// </summary>
    private static VmConstr TxInInfoToPlutusData(TransactionInput input, TransactionOutput output) => Constr(0, TxOutRefToPlutusData(input), OutputToPlutusData(output));

    // ────────────────────── Sorted Inputs ──────────────────────

    private static List<(TransactionInput Input, TransactionOutput Output)> SortAndResolveInputs(
        IEnumerable<TransactionInput> inputs,
        IReadOnlyList<ResolvedInput> utxos) => [.. inputs
            .OrderBy(i => i.TransactionId)
            .ThenBy(i => i.Index)
            .Select(input =>
            {
                ResolvedInput? resolved = utxos.FirstOrDefault(u =>
                    u.Outref.TransactionId == input.TransactionId
                    && u.Outref.Index == input.Index);

                return resolved is not null
                    ? (input, resolved.Output)
                    : throw new InvalidOperationException(
                        $"Input not found in UTxO set: {Convert.ToHexString(input.TransactionId.AsSpan())}#{input.Index}");
            })];

    // ────────────────────── Credential Conversion ──────────────────────

    private static VmConstr CredentialToPlutusData(Credential credential) =>
        // 0 = AddrKeyhash, 1 = ScriptHash
        credential.Type == 0
            ? Constr(0, CopyBytes(credential.Hash.AsSpan()))
            : Constr(1, CopyBytes(credential.Hash.AsSpan()));

    // ────────────────────── Codec PlutusData → VM PlutusData ──────────────────────

    /// <summary>
    /// Converts Codec PlutusData to VM PlutusData.
    /// </summary>
    /// <remarks>Walks with a loop, not recursion, so deeply nested data converts on any thread's stack, as the node accepts it.</remarks>
    public static VmPlutusData CodecPlutusDataToVm(CodecPlutusData codecData)
    {
        if (OpenFrame(codecData, 0) is not { } root)
        {
            return CodecScalarToVm(codecData);
        }

        // One entry per open container: the container, a cursor over its items, and where its
        // converted items start in `done`. Nothing is held for an item not yet reached, so
        // pending work grows with depth, not width.
        Stack<(CodecPlutusData Node, IEnumerator<CodecPlutusData> Items, int Start)> open = new();
        open.Push(root);
        List<VmPlutusData> done = [];
        try
        {
            while (true)
            {
                (CodecPlutusData node, IEnumerator<CodecPlutusData> items, int start) = open.Peek();
                if (items.MoveNext())
                {
                    CodecPlutusData item = items.Current;
                    if (OpenFrame(item, done.Count) is { } child)
                    {
                        open.Push(child);
                    }
                    else
                    {
                        done.Add(CodecScalarToVm(item));
                    }

                    continue;
                }

                _ = open.Pop();
                items.Dispose();
                ImmutableArray<VmPlutusData> converted = [.. CollectionsMarshal.AsSpan(done)[start..]];
                done.RemoveRange(start, converted.Length);
                VmPlutusData closed = node switch
                {
                    PlutusConstr constr => Constr(constr.ConstrIndex, converted),
                    PlutusList => List(converted),
                    _ => Map(Enumerable.Range(0, converted.Length / 2)
                        .Select(i => (converted[2 * i], converted[(2 * i) + 1]))),
                };
                if (open.Count == 0)
                {
                    return closed;
                }

                done.Add(closed);
            }
        }
        finally
        {
            while (open.Count > 0)
            {
                open.Pop().Items.Dispose();
            }
        }
    }

    // One owned cursor per container, in conversion order; leaves do not open a frame.
    private static (CodecPlutusData Node, IEnumerator<CodecPlutusData> Items, int Start)? OpenFrame(CodecPlutusData data, int start) => data switch
    {
        PlutusConstr constr => (data, ((IEnumerable<CodecPlutusData>)constr.Fields).GetEnumerator(), start),
        PlutusList list => (data, ((IEnumerable<CodecPlutusData>)list.Value).GetEnumerator(), start),
        PlutusMap map => (data, new MapItems(map.Value), start),
        _ => null,
    };

    private sealed class MapItems(List<KeyValuePair<CodecPlutusData, CodecPlutusData>> pairs) : IEnumerator<CodecPlutusData>
    {
        private List<KeyValuePair<CodecPlutusData, CodecPlutusData>>.Enumerator _pairs = pairs.GetEnumerator();
        private bool _atKey;

        public CodecPlutusData Current => _atKey ? _pairs.Current.Key : _pairs.Current.Value;

        object System.Collections.IEnumerator.Current => throw new NotSupportedException();

        public bool MoveNext()
        {
            if (_atKey)
            {
                _atKey = false;
                return true;
            }

            _atKey = _pairs.MoveNext();
            return _atKey;
        }

        public void Reset() => throw new NotSupportedException();

        public void Dispose() => _pairs.Dispose();
    }

    private static VmPlutusData CodecScalarToVm(CodecPlutusData codecData) => codecData switch
    {
        PlutusInt i32 => Int(i32.Value),
        PlutusInt64 i64 => Int(i64.Value),
        PlutusUint64 u64 => Int(u64.Value),
        PlutusBigUint bigU => new VmInt(new BigInteger(bigU.Value.Span, isUnsigned: true, isBigEndian: true)),
        PlutusBigNint bigN => new VmInt(-1 - new BigInteger(bigN.Value.Span, isUnsigned: true, isBigEndian: true)),

        PlutusBoundedBytes bb => Bytes(bb.Value),

        PlutusFalse or PlutusVoid => EmptyConstr(0),
        PlutusTrue => EmptyConstr(1),
        PlutusConstr or PlutusList or PlutusMap => throw new InvalidOperationException("A Plutus data container must be converted by the walk."),
        null => throw CborUnionWire.Uninitialized(nameof(PlutusData)),
    };


    // ────────────────────── Time Range ──────────────────────

    private static VmConstr TimeRangeToPlutusData(ulong? validityStart, ulong? ttl, SlotNetworkConfig? slotConfig)
    {
        long Time(ulong slot) => (slotConfig ?? throw new SlotConversionException("A validity bound needs the network's SlotNetworkConfig.")).ToPosixMilliseconds(slot);
        VmPlutusData lowerBound = validityStart.HasValue
            ? Constr(0,
                Constr(1, Int(Time(validityStart.Value))),
                BoolData(true))  // Finite lower bound is inclusive
            : Constr(0,
                EmptyConstr(0),  // NegInf
                BoolData(true)); // Infinite bounds are exclusive by convention

        VmPlutusData upperBound = ttl.HasValue
            ? Constr(0,
                Constr(1, Int(Time(ttl.Value))),
                BoolData(false)) // Finite upper bound is exclusive
            : Constr(0,
                EmptyConstr(2),  // PosInf
                BoolData(true)); // Infinite bounds are exclusive by convention

        return Constr(0, lowerBound, upperBound);
    }

    // ────────────────────── Certificate Conversion (V3) ──────────────────────

    private static VmConstr CertificateToPlutusData(Certificate cert, int protocolVersion) => cert switch
    {
        // Reg = Constr 0 [credential, deposit_option]
        StakeRegistration reg => Constr(0,
            CredentialToPlutusData(reg.StakeCredential),
            OptionNone()),
        RegCert reg => Constr(0,
            CredentialToPlutusData(reg.StakeCredential),
            protocolVersion >= 10 ? OptionSome(Int(reg.Coin)) : OptionNone()),

        // UnReg = Constr 1 [credential, deposit_option]
        StakeDeregistration dereg => Constr(1,
            CredentialToPlutusData(dereg.StakeCredential),
            OptionNone()),
        UnRegCert unreg => Constr(1,
            CredentialToPlutusData(unreg.StakeCredential),
            protocolVersion >= 10 ? OptionSome(Int(unreg.Coin)) : OptionNone()),

        // Deleg = Constr 2 [credential, delegatee]
        StakeDelegation deleg => Constr(2,
            CredentialToPlutusData(deleg.StakeCredential),
            Constr(0, CopyBytes(deleg.PoolKeyHash.AsSpan()))),
        VoteDelegCert voteDeleg => Constr(2,
            CredentialToPlutusData(voteDeleg.StakeCredential),
            Constr(1, DRepToPlutusData(voteDeleg.DRep))),
        StakeVoteDelegCert svDeleg => Constr(2,
            CredentialToPlutusData(svDeleg.StakeCredential),
            Constr(2, CopyBytes(svDeleg.PoolKeyHash.AsSpan()), DRepToPlutusData(svDeleg.DRep))),

        // RegDeleg = Constr 3 [credential, delegatee, deposit]
        StakeRegDelegCert srd => Constr(3,
            CredentialToPlutusData(srd.StakeCredential),
            Constr(0, CopyBytes(srd.PoolKeyHash.AsSpan())),
            Int(srd.Coin)),
        VoteRegDelegCert vrd => Constr(3,
            CredentialToPlutusData(vrd.StakeCredential),
            Constr(1, DRepToPlutusData(vrd.DRep)),
            Int(vrd.Coin)),
        StakeVoteRegDelegCert svrd => Constr(3,
            CredentialToPlutusData(svrd.StakeCredential),
            Constr(2, CopyBytes(svrd.PoolKeyHash.AsSpan()), DRepToPlutusData(svrd.DRep)),
            Int(svrd.Coin)),

        // RegDRep = Constr 4 [credential, deposit]
        RegDrepCert regDrep => Constr(4,
            CredentialToPlutusData(regDrep.DRepCredential),
            Int(regDrep.Coin)),

        // UpdateDRep = Constr 5 [credential]
        UpdateDrepCert updateDrep => Constr(5,
            CredentialToPlutusData(updateDrep.DRepCredential)),

        // UnRegDRep = Constr 6 [credential, deposit]
        UnRegDrepCert unregDrep => Constr(6,
            CredentialToPlutusData(unregDrep.DRepCredential),
            Int(unregDrep.Coin)),

        // PoolRegistration = Constr 7 [operator, vrf_keyhash]
        PoolRegistration poolReg => Constr(7,
            CopyBytes(poolReg.Operator.AsSpan()),
            CopyBytes(poolReg.VrfKeyHash.AsSpan())),

        // PoolRetirement = Constr 8 [pool_keyhash, epoch]
        PoolRetirement poolRet => Constr(8,
            CopyBytes(poolRet.PoolKeyHash.AsSpan()),
            Int(poolRet.Epoch)),

        // AuthCommitteeHot = Constr 9 [cold_credential, hot_credential]
        AuthCommitteeHotCert authHot => Constr(9,
            CredentialToPlutusData(authHot.ColdCredential),
            CredentialToPlutusData(authHot.HotCredential)),

        // ResignCommitteeCold = Constr 10 [cold_credential]
        ResignCommitteeColdCert resign => Constr(10,
            CredentialToPlutusData(resign.ColdCredential)),

        GenesisKeyDelegation => throw new InvalidOperationException($"Unsupported certificate type: {nameof(GenesisKeyDelegation)}"),
        PoolRegistrationWithBlsKey => throw new InvalidOperationException($"Unsupported certificate type: {nameof(PoolRegistrationWithBlsKey)}"),
        MoveInstantaneousRewardsCert => throw new InvalidOperationException($"Unsupported certificate type: {nameof(MoveInstantaneousRewardsCert)}"),
        null => throw CborUnionWire.Uninitialized(nameof(Certificate))
    };

    private static VmConstr DRepToPlutusData(DRep drep) => drep switch
    {
        DRepAddrKeyHash key => Constr(0, Constr(0, CopyBytes(key.KeyHash.AsSpan()))),
        DRepScriptHash script => Constr(0, Constr(1, CopyBytes(script.ScriptHash.AsSpan()))),
        Abstain => EmptyConstr(1),
        DRepNoConfidence => EmptyConstr(2),
        null => throw CborUnionWire.Uninitialized(nameof(DRep))
    };

    // ────────────────────── Voter/Vote Conversion ──────────────────────

    private static VmConstr VoterToPlutusData(Voter voter) =>
        // Voter tag: 0=ConstitutionalCommittee, 1=DRep, 2=StakePool
        // But credential type is encoded in the hash lookup:
        // CC key → Constr 0 [Constr 0 [hash]]  (key credential)
        // CC script → Constr 0 [Constr 1 [hash]]  (script credential)
        // DRep key → Constr 1 [Constr 0 [hash]]
        // DRep script → Constr 1 [Constr 1 [hash]]
        // StakePool → Constr 2 [hash]

        // The Codec Voter stores Tag (0-4 in Aiken) but Chrysalis uses (0=CC, 1=DRep, 2=StakePool)
        // with a separate credential type. Need to check the actual encoding.
        // Looking at the Voter record: Tag and Hash. The full Aiken voters are:
        // ConstitutionalCommitteeScript(hash), ConstitutionalCommitteeKey(hash),
        // DRepScript(hash), DRepKey(hash), StakePoolKey(hash)
        // Chrysalis Codec Voter(Tag, Hash) where Tag encodes the full variant.

        // Tag 0 = ConstitutionalCommitteeKey, 1 = ConstitutionalCommitteeScript (reversed from Aiken?)
        // Actually looking at the CDDL: voter = [0, addr_keyhash | 1, script_hash | 2, addr_keyhash | 3, script_hash | 4, addr_keyhash]
        // So: 0=CC hot key, 1=CC hot script, 2=DRep key, 3=DRep script, 4=SPO key
        voter.Tag switch
        {
            0 => Constr(0, Constr(0, CopyBytes(voter.Hash.AsSpan()))), // CC key
            1 => Constr(0, Constr(1, CopyBytes(voter.Hash.AsSpan()))), // CC script
            2 => Constr(1, Constr(0, CopyBytes(voter.Hash.AsSpan()))), // DRep key
            3 => Constr(1, Constr(1, CopyBytes(voter.Hash.AsSpan()))), // DRep script
            4 => Constr(2, CopyBytes(voter.Hash.AsSpan())),             // SPO key
            _ => throw new InvalidOperationException($"Unknown voter tag: {voter.Tag}")
        };

    private static VmConstr VoteToPlutusData(VotingProcedure procedure) =>
        // Vote: 0=No, 1=Yes, 2=Abstain
        EmptyConstr(procedure.Vote);

    private static VmConstr GovActionIdToPlutusData(GovActionId actionId) => Constr(0, CopyBytes(actionId.TransactionId.AsSpan()), Int(actionId.GovActionIndex));

    // ────────────────────── Withdrawals ──────────────────────

    private static VmMap WithdrawalsToPlutusData(List<(RewardAccount Account, ulong Coin)> sorted)
    {
        List<(VmPlutusData Key, VmPlutusData Value)> entries = [];
        foreach ((RewardAccount account, ulong coin) in sorted)
        {
            entries.Add((CredentialFromRewardAccount(account), Int(coin)));
        }
        return Map(entries);
    }

    private static List<(PolicyId PolicyId, TokenBundleMint Bundle)>? SortMint(MultiAssetMint? mint) =>
        mint is { } m ? [.. m.Value.OrderBy(kv => kv.Key).Select(kv => (kv.Key, kv.Value))] : null;

    private static List<(RewardAccount Account, ulong Coin)> SortWithdrawals(IEnumerable<KeyValuePair<RewardAccount, ulong>>? entries) =>
        entries?.OrderBy(pair =>
        {
            _ = RewardAccountBytes(pair.Key);
            return pair.Key.Value;
        }, RewardAccountComparer.Instance).Select(pair => (pair.Key, pair.Value)).ToList() ?? [];

    private static ReadOnlySpan<byte> RewardAccountBytes(RewardAccount account)
    {
        ReadOnlySpan<byte> bytes = account.Value.Span;
        return bytes.Length == 29 && (bytes[0] & 0xEE) == 0xE0 ? bytes : throw new InvalidOperationException("Invalid reward account");
    }

    private static VmConstr CredentialFromRewardAccount(RewardAccount account)
    {
        ReadOnlySpan<byte> bytes = RewardAccountBytes(account);
        return Constr((bytes[0] & 0x10) != 0 ? 1 : 0, Bytes(bytes[1..].ToArray()));
    }

    // ────────────────────── Script Purpose / Script Info ──────────────────────

    private static readonly string[] PurposeNames = ["spend", "mint", "cert", "reward", "vote", "propose"];

    private static T Pointed<T>(RedeemerInfo redeemer, List<T>? items) =>
        items is not null && redeemer.Index < (ulong)items.Count
            ? items[(int)redeemer.Index]
            : throw new InvalidOperationException($"Redeemer {PurposeNames[redeemer.Tag]}:{redeemer.Index} points at nothing ({items?.Count ?? 0} in the transaction).");

    private static VmConstr BuildScriptPurpose(
        RedeemerInfo redeemer,
        List<(TransactionInput Input, TransactionOutput Output)> sortedInputs,
        List<(PolicyId PolicyId, TokenBundleMint Bundle)>? sortedMint,
        List<Certificate> certificates,
        List<(RewardAccount Account, ulong Coin)> sortedWithdrawals,
        List<Voter> sortedVoters,
        List<ProposalProcedure> proposals,
        int protocolVersion) =>
        redeemer.Tag switch
        {
            0 => Constr(1, TxOutRefToPlutusData(Pointed(redeemer, sortedInputs).Input)),
            1 => Constr(0, CopyBytes(Pointed(redeemer, sortedMint).PolicyId.AsSpan())),
            2 => Constr(3, Int(redeemer.Index), CertificateToPlutusData(Pointed(redeemer, certificates), protocolVersion)),
            3 => Constr(2, CredentialFromRewardAccount(Pointed(redeemer, sortedWithdrawals).Account)),
            4 => Constr(4, VoterToPlutusData(Pointed(redeemer, sortedVoters))),
            5 => Constr(5, Int(redeemer.Index), ProposalProcedureToPlutusData(Pointed(redeemer, proposals))),
            _ => throw new InvalidOperationException($"Unsupported redeemer tag: {redeemer.Tag}")
        };

    private static VmPlutusData? OutputDatum(TransactionOutput output, DataLookupTable lookupTable)
    {
        if (output is AlonzoTransactionOutput alonzo)
        {
            return alonzo.DatumHash is { } hash ? ResolveDatum(hash, lookupTable) : null;
        }

        DatumOption? datum = output is PostAlonzoTransactionOutput postAlonzo ? postAlonzo.Datum : null;
        return datum is DatumHashOption datumHash ? ResolveDatum(datumHash.DatumHash, lookupTable)
            : datum is InlineDatumOption inline ? Plutus.Cbor.CborReader.DecodePlutusData(inline.Data.GetValue()) : null;
    }

    private static VmPlutusData? ResolveDatum(DatumHash datumHash, DataLookupTable lookupTable)
    {
        byte[]? datumCbor = lookupTable.GetDatum(datumHash);
        if (datumCbor is null)
        {
            return null;
        }

        CodecPlutusData codecDatum = CborSerializer.Deserialize<CodecPlutusData>(datumCbor);
        return CodecPlutusDataToVm(codecDatum);
    }

    private static VmConstr ProposalProcedureToPlutusData(ProposalProcedure procedure) => Constr(0,
            Int(procedure.Deposit),
            CredentialFromRewardAccount(procedure.RewardAccount),
            GovActionToPlutusData(procedure.GovAction));

    private static VmConstr GovActionToPlutusData(GovAction action) => action switch
    {
        ParameterChangeAction pca => Constr(0,
            pca.ActionId is not null ? OptionSome(GovActionIdToPlutusData(pca.ActionId.Value)) : OptionNone(),
            ChangedParameters(pca.ProtocolParamUpdate),
            pca.PolicyHash is { } policyHash ? OptionSome(CopyBytes(policyHash.AsSpan())) : OptionNone()),

        HardForkInitiationAction hf => Constr(1,
            hf.ActionId is not null ? OptionSome(GovActionIdToPlutusData(hf.ActionId.Value)) : OptionNone(),
            Constr(0, Int(hf.ProtocolVersion.Major), Int(hf.ProtocolVersion.SequenceNumber))),

        TreasuryWithdrawalsAction tw => Constr(2,
            WithdrawalsToPlutusData(SortWithdrawals(tw.Withdrawals)),
            tw.PolicyHash is { } policyHash ? OptionSome(CopyBytes(policyHash.AsSpan())) : OptionNone()),

        NoConfidence nc => Constr(3,
            nc.ActionId is not null ? OptionSome(GovActionIdToPlutusData(nc.ActionId.Value)) : OptionNone()),

        UpdateCommittee uc => Constr(4,
            uc.ActionId is not null ? OptionSome(GovActionIdToPlutusData(uc.ActionId.Value)) : OptionNone(),
            List(uc.MembersToRemove.OrderByDescending(c => c.Type).ThenBy(c => c.Hash)
                .Select(c => (VmPlutusData)CredentialToPlutusData(c))),
            Map(uc.MembersToAdd.Value.OrderByDescending(pair => pair.Key.Type).ThenBy(pair => pair.Key.Hash)
                .Select(pair => ((VmPlutusData)CredentialToPlutusData(pair.Key), (VmPlutusData)Int(pair.Value)))),
            Constr(0, Ratio(uc.Threshold))),

        NewConstitution nca => Constr(5,
            nca.ActionId is not null ? OptionSome(GovActionIdToPlutusData(nca.ActionId.Value)) : OptionNone(),
            Constr(0, nca.Constitution.GuardrailsScriptHash is { } guardrails
                ? OptionSome(CopyBytes(guardrails.AsSpan()))
                : OptionNone())),

        InfoAction => EmptyConstr(6),

        null => throw CborUnionWire.Uninitialized(nameof(GovAction))
    };

    private static VmPlutusData[] Ratio(CborRationalNumber ratio)
    {
        if (ratio.Denominator == 0) { throw new InvalidOperationException("A ratio has a zero denominator."); }
        ulong divisor = (ulong)BigInteger.GreatestCommonDivisor(ratio.Numerator, ratio.Denominator);
        return [Int(ratio.Numerator / divisor), Int(ratio.Denominator / divisor)];
    }

    private static VmMap ChangedParameters(ProtocolParamUpdate update) => update switch
    {
        ConwayProtocolParamUpdate conway => ChangedParameters(conway),
        BabbageProtocolParamUpdate => CborSerializer.Deserialize<ProtocolParamUpdate>(CborSerializer.Serialize(update)) is ConwayProtocolParamUpdate decoded
            ? ChangedParameters(decoded)
            : throw new NotSupportedException("A parameter change holds a protocol parameter Conway does not have (12 to 15)."),
        DijkstraProtocolParamUpdate => throw new NotSupportedException("A parameter change holds a Dijkstra protocol parameter (34 to 56), which a script context does not carry yet."),
        null => throw CborUnionWire.Uninitialized(nameof(ProtocolParamUpdate)),
    };

    private static VmMap ChangedParameters(ConwayProtocolParamUpdate u)
    {
        List<(VmPlutusData Key, VmPlutusData Value)> entries = [];
        if (u.MinFeeA is { } p0) { entries.Add((Int(0), Int(p0))); }
        if (u.MinFeeB is { } p1) { entries.Add((Int(1), Int(p1))); }
        if (u.MaxBlockBodySize is { } p2) { entries.Add((Int(2), Int(p2))); }
        if (u.MaxTransactionSize is { } p3) { entries.Add((Int(3), Int(p3))); }
        if (u.MaxBlockHeaderSize is { } p4) { entries.Add((Int(4), Int(p4))); }
        if (u.KeyDeposit is { } p5) { entries.Add((Int(5), Int(p5))); }
        if (u.PoolDeposit is { } p6) { entries.Add((Int(6), Int(p6))); }
        if (u.MaxEpoch is { } p7) { entries.Add((Int(7), Int(p7))); }
        if (u.NOpt is { } p8) { entries.Add((Int(8), Int(p8))); }
        if (u.PoolPledgeInfluence is { } p9) { entries.Add((Int(9), List(Ratio(p9)))); }
        if (u.ExpansionRate is { } p10) { entries.Add((Int(10), List(Ratio(p10)))); }
        if (u.TreasuryGrowthRate is { } p11) { entries.Add((Int(11), List(Ratio(p11)))); }
        if (u.MinPoolCost is { } p16) { entries.Add((Int(16), Int(p16))); }
        if (u.AdaPerUtxoByte is { } p17) { entries.Add((Int(17), Int(p17))); }
        if (u.CostModels is { } p18) { entries.Add((Int(18), CostModels(p18))); }
        if (u.ExecutionCosts is { } p19) { entries.Add((Int(19), List([List(Ratio(p19.MemPrice)), List(Ratio(p19.StepPrice))]))); }
        if (u.MaxTxExUnits is { } p20) { entries.Add((Int(20), List([Int(p20.Mem), Int(p20.Steps)]))); }
        if (u.MaxBlockExUnits is { } p21) { entries.Add((Int(21), List([Int(p21.Mem), Int(p21.Steps)]))); }
        if (u.MaxValueSize is { } p22) { entries.Add((Int(22), Int(p22))); }
        if (u.CollateralPercentage is { } p23) { entries.Add((Int(23), Int(p23))); }
        if (u.MaxCollateralInputs is { } p24) { entries.Add((Int(24), Int(p24))); }
        if (u.PoolVotingThresholds is { } p25)
        {
            entries.Add((Int(25), List([
                List(Ratio(p25.MotionNoConfidence)), List(Ratio(p25.CommitteeNormal)),
                List(Ratio(p25.CommitteeNoConfidence)), List(Ratio(p25.HardForkInitiation)), List(Ratio(p25.SecurityRelevantThreshold))
            ])));
        }
        if (u.DRepVotingThresholds is { } p26)
        {
            entries.Add((Int(26), List([
                List(Ratio(p26.MotionNoConfidence)), List(Ratio(p26.CommitteeNormal)),
                List(Ratio(p26.CommitteeNoConfidence)), List(Ratio(p26.UpdateConstitution)), List(Ratio(p26.HardForkInitiation)), List(Ratio(p26.PPNetworkGroup)),
                List(Ratio(p26.PPEconomicGroup)), List(Ratio(p26.PPTechnicalGroup)), List(Ratio(p26.PPGovernanceGroup)), List(Ratio(p26.TreasuryWithdrawal))
            ])));
        }
        if (u.MinCommitteeSize is { } p27) { entries.Add((Int(27), Int(p27))); }
        if (u.CommitteeTermLimit is { } p28) { entries.Add((Int(28), Int(p28))); }
        if (u.GovActionLifetime is { } p29) { entries.Add((Int(29), Int(p29))); }
        if (u.GovActionDeposit is { } p30) { entries.Add((Int(30), Int(p30))); }
        if (u.DRepDeposit is { } p31) { entries.Add((Int(31), Int(p31))); }
        if (u.DRepInactivityPeriod is { } p32) { entries.Add((Int(32), Int(p32))); }
        if (u.MinFeeRefScriptCostPerByte is { } p33) { entries.Add((Int(33), List(Ratio(p33)))); }
        return Map(entries);
    }

    private static VmMap CostModels(CostMdls models)
    {
        static VmList Costs(CborList<long> costs) => List(costs.Select(cost => (VmPlutusData)Int(cost)));
        if (!models.Raw.IsEmpty)
        {
            return Map(CborMap<int, CborList<long>>.Read(models.Raw).OrderBy(pair => pair.Key)
                .Select(pair => ((VmPlutusData)Int(pair.Key), (VmPlutusData)Costs(pair.Value))));
        }
        List<(VmPlutusData Key, VmPlutusData Value)> entries = [];
        if (models.PlutusV1 is { } v1) { entries.Add((Int(0), Costs(v1))); }
        if (models.PlutusV2 is { } v2) { entries.Add((Int(1), Costs(v2))); }
        if (models.PlutusV3 is { } v3) { entries.Add((Int(2), Costs(v3))); }
        return Map(entries);
    }

    // ────────────────────── Redeemer/Data Info ──────────────────────

    private static VmMap RedeemersToPlutusData(
        List<RedeemerInfo> redeemers,
        List<(TransactionInput Input, TransactionOutput Output)> sortedInputs,
        List<(PolicyId PolicyId, TokenBundleMint Bundle)>? sortedMint,
        List<Certificate> certificates,
        List<(RewardAccount Account, ulong Coin)> sortedWithdrawals,
        List<Voter> sortedVoters,
        List<ProposalProcedure> proposals,
        int protocolVersion)
    {
        List<(VmPlutusData Key, VmPlutusData Value)> entries = [];

        // Sort redeemers by (tag, index)
        IOrderedEnumerable<RedeemerInfo> sorted = redeemers.OrderBy(r => r.Tag).ThenBy(r => r.Index);

        foreach (RedeemerInfo redeemer in sorted)
        {
            VmConstr purpose = BuildScriptPurpose(redeemer, sortedInputs, sortedMint, certificates,
                sortedWithdrawals, sortedVoters, proposals, protocolVersion);

            VmPlutusData redeemerData = CodecPlutusDataToVm(CborSerializer.Deserialize<CodecPlutusData>(redeemer.DataCbor));
            entries.Add((purpose, redeemerData));
        }

        return Map(entries);
    }

    private static VmMap DataInfoToPlutusData(PostAlonzoTransactionWitnessSet witnessSet)
    {
        if (witnessSet.PlutusDataSet is not { } datums)
        {
            return EmptyMap();
        }

        List<(VmPlutusData Key, VmPlutusData Value)> entries = [];

        foreach (CodecPlutusData datum in datums)
        {
            byte[] datumBytes = CborSerializer.Serialize(datum);
            byte[] hash = HashUtil.Blake2b256(datumBytes);
            entries.Add((Bytes(hash), CodecPlutusDataToVm(datum)));
        }

        // Sort by datum hash
        entries.Sort((a, b) =>
        {
            VmBytes aKey = (VmBytes)a.Key;
            VmBytes bKey = (VmBytes)b.Key;
            return aKey.Value.Span.SequenceCompareTo(bKey.Value.Span);
        });

        return Map(entries.Where((entry, index) => index == 0
            || !((VmBytes)entry.Key).Value.Span.SequenceEqual(((VmBytes)entries[index - 1].Key).Value.Span)));
    }

    // ────────────────────── Votes Info ──────────────────────

    private static VmMap VotesToPlutusData(VotingProcedures? votingProcedures)
    {
        if (votingProcedures?.Value is null || votingProcedures.Value.Count == 0)
        {
            return EmptyMap();
        }

        List<(VmPlutusData Key, VmPlutusData Value)> entries = [];

        // Sort voters by (sort_index, hash) — port of Aiken sort_voters
        foreach ((Voter voter, GovActionIdVotingProcedure actions) in
            votingProcedures.Value
                .OrderBy(kv => VoterSortIndex(kv.Key))
                .ThenBy(kv => kv.Key.Hash))
        {
            List<(VmPlutusData Key, VmPlutusData Value)> actionEntries = [];

            // Sort actions by (tx_id, action_index) — port of Aiken sort_gov_action_id
            foreach ((GovActionId actionId, VotingProcedure procedure) in
                actions.Value
                    .OrderBy(kv => kv.Key.TransactionId)
                    .ThenBy(kv => kv.Key.GovActionIndex))
            {
                actionEntries.Add((GovActionIdToPlutusData(actionId), VoteToPlutusData(procedure)));
            }
            entries.Add((VoterToPlutusData(voter), Map(actionEntries)));
        }

        return Map(entries);
    }

    private static List<Voter> SortVoters(VotingProcedures? votes) => votes?.Value?.Keys
        .OrderBy(VoterSortIndex).ThenBy(v => v.Hash).ToList() ?? [];

    /// <summary>
    /// Voter sort index matching Aiken's sort_voters:
    /// CC script=0, CC key=1, DRep script=2, DRep key=3, SPO key=4.
    /// CDDL tags: 0=CC key, 1=CC script, 2=DRep key, 3=DRep script, 4=SPO key.
    /// </summary>
    private static int VoterSortIndex(Voter voter) => voter.Tag switch
    {
        1 => 0, // CC script
        0 => 1, // CC key
        3 => 2, // DRep script
        2 => 3, // DRep key
        4 => 4, // SPO key
        _ => 5
    };

    private static VmList Signatories(ConwayTransactionBody body) => List(body.RequiredSigners?
        .OrderBy(s => s)
        .Select(s => (VmPlutusData)CopyBytes(s.AsSpan())) ?? []);

    // ────────────────────── Plutus V1 and V2 ──────────────────────

    private static VmConstr LegacyTxOutRef(TransactionInput input) => Constr(0, Constr(0, CopyBytes(input.TransactionId.AsSpan())), Int(input.Index));

    private static VmConstr StakingHash(VmPlutusData credential) => Constr(0, credential);

    private static VmConstr OutputV1(TransactionOutput output, string where)
    {
        if (output.InlineDatumRaw is not null)
        {
            throw new NotSupportedException($"Plutus V1 cannot translate an inline datum on {where}.");
        }

        return Constr(0, AddressToPlutusData(output.Address), ValueToPlutusData(output.Amount),
            output.DatumHash is { } hash ? OptionSome(CopyBytes(hash.AsSpan())) : OptionNone());
    }

    private static VmConstr LegacyCertificate(int language, Certificate certificate) => certificate switch
    {
        StakeRegistration reg => Constr(0, StakingHash(CredentialToPlutusData(reg.StakeCredential))),
        RegCert reg => Constr(0, StakingHash(CredentialToPlutusData(reg.StakeCredential))),
        StakeDeregistration dereg => Constr(1, StakingHash(CredentialToPlutusData(dereg.StakeCredential))),
        UnRegCert dereg => Constr(1, StakingHash(CredentialToPlutusData(dereg.StakeCredential))),
        StakeDelegation deleg => Constr(2, StakingHash(CredentialToPlutusData(deleg.StakeCredential)), CopyBytes(deleg.PoolKeyHash.AsSpan())),
        PoolRegistration pool => Constr(3, CopyBytes(pool.Operator.AsSpan()), CopyBytes(pool.VrfKeyHash.AsSpan())),
        PoolRetirement pool => Constr(4, CopyBytes(pool.PoolKeyHash.AsSpan()), Int(pool.Epoch)),
        null => throw CborUnionWire.Uninitialized(nameof(Certificate)),
        _ => throw new NotSupportedException($"Plutus V{language} cannot translate certificate {certificate.Value?.GetType().Name}.")
    };

    private static IEnumerable<(VmPlutusData Key, VmPlutusData Value)> LegacyWithdrawals(List<(RewardAccount Account, ulong Coin)> sorted) =>
        // A legacy view uses the Plutus key order, not the ledger order used by a redeemer pointer.
        sorted.OrderBy(w => RewardAccountBytes(w.Account)[0] & 0x10)
            .ThenBy(w => w.Account.Value[1..], ByteMemoryComparer.Instance)
            .Select(w => ((VmPlutusData)StakingHash(CredentialFromRewardAccount(w.Account)), (VmPlutusData)Int(w.Coin)));

    private static VmConstr LegacyPurpose(int language, int tag, ulong index,
        List<(TransactionInput Input, TransactionOutput Output)> sortedInputs,
        List<(PolicyId PolicyId, TokenBundleMint Bundle)>? sortedMint,
        List<Certificate> certificates, List<(RewardAccount Account, ulong Coin)> sortedWithdrawals) => tag switch
        {
            0 when index < (ulong)sortedInputs.Count => Constr(1, LegacyTxOutRef(sortedInputs[(int)index].Input)),
            1 when sortedMint is not null && index < (ulong)sortedMint.Count => Constr(0, CopyBytes(sortedMint[(int)index].PolicyId.AsSpan())),
            2 when index < (ulong)certificates.Count => Constr(3, LegacyCertificate(language, certificates[(int)index])),
            3 when index < (ulong)sortedWithdrawals.Count => Constr(2, StakingHash(CredentialFromRewardAccount(sortedWithdrawals[(int)index].Account))),
            _ => throw new InvalidOperationException($"Plutus V{language} redeemer tag {tag}, index {index} points at nothing.")
        };

    internal static VmPlutusData BuildLegacyTxInfo(int language, ConwayTransactionBody body, PostAlonzoTransactionWitnessSet witnessSet,
        IReadOnlyList<ResolvedInput> utxos, SlotNetworkConfig? slotConfig,
        List<(TransactionInput Input, TransactionOutput Output)> sortedInputs,
        List<(PolicyId PolicyId, TokenBundleMint Bundle)>? sortedMint,
        List<Certificate> certificates, List<(RewardAccount Account, ulong Coin)> sortedWithdrawals, List<RedeemerInfo> redeemers)
    {
        string? governance = body.VotingProcedures?.Value.Count > 0 ? "voting procedures"
            : body.ProposalProcedures?.Count > 0 ? "proposal procedures"
            : body.Donation is > 0 ? "donation"
            : body.TreasuryValue.HasValue ? "treasury value" : null;
        if (governance is not null)
        {
            throw new NotSupportedException($"Plutus V{language} cannot translate a transaction with {governance}.");
        }

        bool v1 = language == 1;
        VmPlutusData Input((TransactionInput Input, TransactionOutput Output) pair, string source) => Constr(0,
            LegacyTxOutRef(pair.Input), v1 ? OutputV1(pair.Output, $"{source} {pair.Input.TransactionId}#{pair.Input.Index}")
                : OutputToPlutusData(pair.Output));
        List<VmPlutusData> fields = [List(sortedInputs.Select(pair => Input(pair, "input")))];
        VmList references = body.ReferenceInputs is { } inputs
            ? List(SortAndResolveInputs(inputs, utxos).Select(pair => Input(pair, "reference input"))) : EmptyList();
        if (!v1)
        {
            fields.Add(references);
        }

        IEnumerable<(VmPlutusData Key, VmPlutusData Value)> withdrawals = LegacyWithdrawals(sortedWithdrawals);
        ImmutableArray<(VmPlutusData Key, VmPlutusData Value)> datums = DataInfoToPlutusData(witnessSet).Entries;
        fields.AddRange([
            List(body.Outputs.Select((output, index) => v1 ? OutputV1(output, $"output {index}") : OutputToPlutusData(output))),
            Ada(body.Fee), Map([.. Ada(0).Entries, .. MintToPlutusData(body.Mint).Entries]),
            List(certificates.Select(certificate => LegacyCertificate(language, certificate))),
            v1 ? List(withdrawals.Select(w => Constr(0, w.Key, w.Value))) : Map(withdrawals),
            TimeRangeToPlutusData(body.ValidityIntervalStart, body.TimeToLive, slotConfig), Signatories(body)]);
        if (!v1)
        {
            fields.Add(Map(redeemers.OrderBy(r => r.Tag).ThenBy(r => r.Index).Select(r => (
                (VmPlutusData)LegacyPurpose(language, r.Tag, r.Index, sortedInputs, sortedMint, certificates, sortedWithdrawals),
                CodecPlutusDataToVm(CborSerializer.Deserialize<CodecPlutusData>(r.DataCbor))))));
        }
        fields.Add(v1 ? List(datums.Select(d => Constr(0, d.Key, d.Value))) : Map(datums));
        fields.Add(Constr(0, Bytes(HashUtil.Blake2b256(CborSerializer.Serialize(body)))));
        return new VmConstr(BigInteger.Zero, [.. fields]);
    }

    internal static List<VmPlutusData> LegacyArguments(int language, VmPlutusData txInfo, RedeemerInfo redeemer, VmPlutusData? datum,
        List<(TransactionInput Input, TransactionOutput Output)> sortedInputs,
        List<(PolicyId PolicyId, TokenBundleMint Bundle)>? sortedMint,
        List<Certificate> certificates, List<(RewardAccount Account, ulong Coin)> sortedWithdrawals)
    {
        VmConstr purpose = LegacyPurpose(language, redeemer.Tag, redeemer.Index, sortedInputs, sortedMint, certificates, sortedWithdrawals);
        if (redeemer.Tag == 0 && datum is null)
        {
            (TransactionInput input, TransactionOutput output) = sortedInputs[(int)redeemer.Index];
            string reason = output.DatumHash is { } hash
                ? $"datum hash {hash} has no datum in the witness set" : "output has no datum";
            throw new InvalidOperationException($"Plutus V{language} spend {input.TransactionId}#{input.Index}: {reason}.");
        }

        VmPlutusData data = CodecPlutusDataToVm(CborSerializer.Deserialize<CodecPlutusData>(redeemer.DataCbor));
        VmConstr context = Constr(0, txInfo, purpose);
        return redeemer.Tag == 0 ? [datum!, data, context] : [data, context];
    }

    // ────────────────────── TxInfo V3 ──────────────────────

    /// <summary>
    /// Builds TxInfoV3 as VM PlutusData from a Conway transaction body.
    /// Port of Aiken TxInfoV3::from_transaction.
    /// </summary>
    /// <exception cref="SlotConversionException">A validity bound is outside <paramref name="slotConfig"/>, or there is a bound and no <paramref name="slotConfig"/>.</exception>
    /// <exception cref="NotSupportedException">An input, reference input or output uses a Byron address.</exception>
    public static VmPlutusData BuildTxInfoV3(
        ConwayTransactionBody body,
        PostAlonzoTransactionWitnessSet witnessSet,
        IReadOnlyList<ResolvedInput> utxos,
        SlotNetworkConfig? slotConfig) => BuildTxInfoV3(body, witnessSet, utxos, slotConfig, Plutus.VM.EvalTx.Evaluator.LatestProtocolVersion);

    /// <summary>Builds a Conway transaction's V3 view at the specified protocol version.</summary>
    /// <param name="body">The Conway transaction body.</param>
    /// <param name="witnessSet">The transaction witnesses.</param>
    /// <param name="utxos">The outputs that resolve the transaction's inputs.</param>
    /// <param name="slotConfig">The network configuration for converting slot bounds.</param>
    /// <param name="protocolVersion">The major protocol version, which controls registration and deregistration deposits.</param>
    /// <exception cref="InvalidOperationException">A redeemer points at nothing, an account is invalid, or a ratio has a zero denominator.</exception>
    /// <exception cref="NotSupportedException">A Byron address or an older protocol parameter cannot be translated.</exception>
    public static VmPlutusData BuildTxInfoV3(
        ConwayTransactionBody body,
        PostAlonzoTransactionWitnessSet witnessSet,
        IReadOnlyList<ResolvedInput> utxos,
        SlotNetworkConfig? slotConfig,
        int protocolVersion)
    {
        ArgumentNullException.ThrowIfNull(utxos);
        return BuildTxInfoV3(body, witnessSet, utxos, slotConfig, EvaluationRedeemers(witnessSet.Redeemers), protocolVersion);
    }

    private static VmConstr BuildTxInfoV3(
        ConwayTransactionBody body,
        PostAlonzoTransactionWitnessSet witnessSet,
        IReadOnlyList<ResolvedInput> utxos,
        SlotNetworkConfig? slotConfig,
        List<RedeemerInfo> redeemers,
        int protocolVersion)
    {
        // Sort and resolve inputs
        List<(TransactionInput Input, TransactionOutput Output)> sortedInputs =
            SortAndResolveInputs(body.Inputs, utxos);

        // Reference inputs
        List<(TransactionInput Input, TransactionOutput Output)> referenceInputs =
            body.ReferenceInputs is { } presentReferenceInputs
                ? SortAndResolveInputs(presentReferenceInputs, utxos)
                : [];

        // Sorted mint
        List<(PolicyId PolicyId, TokenBundleMint Bundle)>? sortedMint = SortMint(body.Mint);

        // Certificates
        List<Certificate> certificates = body.Certificates?.ToList() ?? [];

        // Withdrawals — sorted by parsed address (network, credential type, hash) like Aiken
        List<(RewardAccount Account, ulong Coin)> sortedWithdrawals = SortWithdrawals(body.Withdrawals?.Value);

        // Proposals
        List<ProposalProcedure> proposals = body.ProposalProcedures?.ToList() ?? [];

        // Voters — sorted by (sort_index, hash) like Aiken sort_voters
        List<Voter> sortedVoters = SortVoters(body.VotingProcedures);

        // Build TxId (hash of serialized body)
        byte[] txBodyBytes = CborSerializer.Serialize(body);
        byte[] txId = HashUtil.Blake2b256(txBodyBytes);

        // TxInfoV3 = Constr 0 [inputs, ref_inputs, outputs, fee, mint, certs, withdrawals,
        //                      valid_range, signatories, redeemers, data, tx_id, votes,
        //                      proposals, treasury_amount, treasury_donation]
        return Constr(0,
            // inputs
            List(sortedInputs.Select(i => TxInInfoToPlutusData(i.Input, i.Output))),
            // reference_inputs
            List(referenceInputs.Select(i => TxInInfoToPlutusData(i.Input, i.Output))),
            // outputs
            List(body.Outputs.Select(OutputToPlutusData)),
            // fee
            Int(body.Fee),
            // mint
            MintToPlutusData(body.Mint),
            // certificates
            List(certificates.Select(cert => CertificateToPlutusData(cert, protocolVersion))),
            // withdrawals
            WithdrawalsToPlutusData(sortedWithdrawals),
            // valid_range
            TimeRangeToPlutusData(body.ValidityIntervalStart, body.TimeToLive, slotConfig),
            // signatories
            Signatories(body),
            // redeemers (map of purpose → redeemer data)
            RedeemersToPlutusData(redeemers, sortedInputs, sortedMint, certificates,
                sortedWithdrawals, sortedVoters, proposals, protocolVersion),
            // data (map of datum_hash → datum)
            DataInfoToPlutusData(witnessSet),
            // tx_id
            Bytes(txId),
            // votes
            VotesToPlutusData(body.VotingProcedures),
            // proposal_procedures
            List(proposals.Select(ProposalProcedureToPlutusData)),
            // current_treasury_amount
            body.TreasuryValue.HasValue ? OptionSome(Int(body.TreasuryValue.Value)) : OptionNone(),
            // treasury_donation
            body.Donation is > 0 ? OptionSome(Int(body.Donation.Value)) : OptionNone()
        );
    }

    // ────────────────────── Script Context V3 ──────────────────────

    /// <summary>
    /// Builds a V3 ScriptContext for a specific redeemer.
    /// ScriptContext = Constr 0 [tx_info, redeemer_data, script_info]
    /// </summary>
    public static VmPlutusData BuildScriptContextV3(
        VmPlutusData txInfo,
        RedeemerInfo redeemer,
        List<(TransactionInput Input, TransactionOutput Output)> sortedInputs,
        List<(PolicyId PolicyId, TokenBundleMint Bundle)>? sortedMint,
        List<Certificate> certificates,
        List<(RewardAccount Account, ulong Coin)> sortedWithdrawals,
        List<Voter> sortedVoters,
        List<ProposalProcedure> proposals,
        DataLookupTable lookupTable) => BuildScriptContextV3(txInfo, redeemer, sortedInputs, sortedMint, certificates,
            sortedWithdrawals, sortedVoters, proposals, lookupTable, Plutus.VM.EvalTx.Evaluator.LatestProtocolVersion);

    /// <summary>Builds a V3 script context for the given redeemer and protocol version.</summary>
    /// <param name="txInfo">The translated transaction view.</param>
    /// <param name="redeemer">The redeemer naming the script's purpose.</param>
    /// <param name="sortedInputs">The resolved inputs in ledger order.</param>
    /// <param name="sortedMint">The mint entries in ledger order, or null without mint.</param>
    /// <param name="certificates">The certificates in transaction order.</param>
    /// <param name="sortedWithdrawals">The withdrawals in ledger order.</param>
    /// <param name="sortedVoters">The voters in ledger order.</param>
    /// <param name="proposals">The proposals in transaction order.</param>
    /// <param name="lookupTable">The transaction's datum and script lookup.</param>
    /// <param name="protocolVersion">The major protocol version for translating the script's purpose.</param>
    public static VmPlutusData BuildScriptContextV3(
        VmPlutusData txInfo, RedeemerInfo redeemer,
        List<(TransactionInput Input, TransactionOutput Output)> sortedInputs,
        List<(PolicyId PolicyId, TokenBundleMint Bundle)>? sortedMint,
        List<Certificate> certificates, List<(RewardAccount Account, ulong Coin)> sortedWithdrawals,
        List<Voter> sortedVoters, List<ProposalProcedure> proposals, DataLookupTable lookupTable,
        int protocolVersion)
    {
        ArgumentNullException.ThrowIfNull(txInfo);
        ArgumentNullException.ThrowIfNull(redeemer);
        ArgumentNullException.ThrowIfNull(sortedInputs);
        ArgumentNullException.ThrowIfNull(certificates);
        ArgumentNullException.ThrowIfNull(sortedWithdrawals);
        ArgumentNullException.ThrowIfNull(sortedVoters);
        ArgumentNullException.ThrowIfNull(proposals);
        ArgumentNullException.ThrowIfNull(lookupTable);

        VmConstr scriptInfo = BuildScriptPurpose(redeemer, sortedInputs, sortedMint, certificates, sortedWithdrawals, sortedVoters, proposals, protocolVersion);
        if (redeemer.Tag == 0)
        {
            VmPlutusData? datum = OutputDatum(sortedInputs[(int)redeemer.Index].Output, lookupTable);
            scriptInfo = Constr(1, scriptInfo.Fields[0], datum is null ? OptionNone() : OptionSome(datum));
        }
        VmPlutusData redeemerData = CodecPlutusDataToVm(CborSerializer.Deserialize<CodecPlutusData>(redeemer.DataCbor));

        return Constr(0, txInfo, redeemerData, scriptInfo);
    }

    // ────────────────────── Find Script ──────────────────────

    /// <summary>
    /// Finds the script bytes and optional datum for a redeemer.
    /// Port of Aiken find_script.
    /// </summary>
    public static (byte[] ScriptBytes, int Version, VmPlutusData? Datum) FindScript(
        RedeemerInfo redeemer,
        ConwayTransactionBody body,
        IReadOnlyList<ResolvedInput> utxos,
        DataLookupTable lookupTable)
    {
        ArgumentNullException.ThrowIfNull(redeemer);
        ArgumentNullException.ThrowIfNull(utxos);
        ArgumentNullException.ThrowIfNull(lookupTable);

        (byte[] scriptBytes, int version, VmPlutusData? datum, _) = FindScript(redeemer, SortAndResolveInputs(body.Inputs, utxos), SortMint(body.Mint), body.Certificates?.ToList() ?? [],
            SortWithdrawals(body.Withdrawals?.Value), SortVoters(body.VotingProcedures), body.ProposalProcedures?.ToList() ?? [], lookupTable);
        return (scriptBytes, version, datum);
    }

    private static (byte[] ScriptBytes, int Version, VmPlutusData? Datum, ScriptHash Hash) FindScript(
        RedeemerInfo redeemer,
        List<(TransactionInput Input, TransactionOutput Output)> sortedInputs,
        List<(PolicyId PolicyId, TokenBundleMint Bundle)>? sortedMint,
        List<Certificate> certificates, List<(RewardAccount Account, ulong Coin)> sortedWithdrawals,
        List<Voter> sortedVoters, List<ProposalProcedure> proposals, DataLookupTable lookupTable)
    {
        switch (redeemer.Tag)
        {
            case 0: // Spend
                {
                    (_, TransactionOutput output) = Pointed(redeemer, sortedInputs);
                    ReadOnlyMemory<byte> addressBytes = output switch
                    {
                        PostAlonzoTransactionOutput p => p.Address.Value,
                        AlonzoTransactionOutput a => a.Address.Value,
                        ByronTxOut => throw new InvalidOperationException("Unknown output type"),
                        null => throw CborUnionWire.Uninitialized(nameof(TransactionOutput))
                    };

                    byte[]? scriptHash = GetPaymentScriptHash(addressBytes) ?? throw new InvalidOperationException("Spend input does not have a script payment credential");
                    (byte[] scriptBytes, int version)? script = lookupTable.GetScript(new ScriptHash(scriptHash)) ?? throw new InvalidOperationException($"Script not found: {Convert.ToHexString(scriptHash)}");

                    // Resolve datum
                    VmPlutusData? datum = OutputDatum(output, lookupTable);

                    return (script.Value.scriptBytes, script.Value.version, datum, new ScriptHash(scriptHash));
                }

            case 1: // Mint
                {
                    byte[] policyId = Pointed(redeemer, sortedMint).PolicyId.ToArray();
                    (byte[] scriptBytes, int version)? script = lookupTable.GetScript(new ScriptHash(policyId)) ?? throw new InvalidOperationException($"Minting script not found: {Convert.ToHexString(policyId)}");
                    return (script.Value.scriptBytes, script.Value.version, null, new ScriptHash(policyId));
                }

            case 3: // Reward
                {
                    ReadOnlySpan<byte> rewardBytes = RewardAccountBytes(Pointed(redeemer, sortedWithdrawals).Account);
                    bool isScript = (rewardBytes[0] & 0x10) != 0;
                    if (!isScript)
                    {
                        throw new InvalidOperationException("Non-script withdrawal");
                    }

                    byte[] hash = rewardBytes.Slice(1, 28).ToArray();
                    (byte[] scriptBytes, int version)? script = lookupTable.GetScript(new ScriptHash(hash)) ?? throw new InvalidOperationException($"Withdrawal script not found: {Convert.ToHexString(hash)}");
                    return (script.Value.scriptBytes, script.Value.version, null, new ScriptHash(hash));
                }

            case 2: // Cert
                {
                    Certificate cert = Pointed(redeemer, certificates);
                    byte[]? hash = GetCertificateScriptHash(cert) ?? throw new InvalidOperationException("Certificate does not have a script credential");
                    (byte[] scriptBytes, int version)? script = lookupTable.GetScript(new ScriptHash(hash)) ?? throw new InvalidOperationException($"Certificate script not found: {Convert.ToHexString(hash)}");
                    return (script.Value.scriptBytes, script.Value.version, null, new ScriptHash(hash));
                }

            case 4: // Vote
                {
                    Voter voter = Pointed(redeemer, sortedVoters);
                    if (voter.Tag is not (1 or 3)) { throw new InvalidOperationException("Voter does not have a script credential"); }
                    ScriptHash hash = new(voter.Hash.AsSpan());
                    (byte[] bytes, int version) = lookupTable.GetScript(hash) ?? throw new InvalidOperationException($"Voting script not found: {Convert.ToHexString(hash.AsSpan())}");
                    return (bytes, version, null, hash);
                }

            case 5: // Propose
                {
                    ScriptHash policy = Pointed(redeemer, proposals).GovAction.PolicyHash
                        ?? throw new InvalidOperationException("Proposal does not have a policy script");
                    (byte[] bytes, int version) = lookupTable.GetScript(policy) ?? throw new InvalidOperationException($"Proposal script not found: {Convert.ToHexString(policy.AsSpan())}");
                    return (bytes, version, null, policy);
                }

            default:
                throw new InvalidOperationException($"Unsupported redeemer tag: {redeemer.Tag}");
        }
    }

    private static byte[]? GetCertificateScriptHash(Certificate cert) =>
        CertificateCredential.WitnessCredential(cert) is { Type: 1 } credential ? credential.Hash.ToArray() : null;

    // ────────────────────── Redeemer Extraction ──────────────────────

    /// <inheritdoc/>
    public static List<RedeemerInfo> ExtractRedeemers(Redeemers? redeemers) => redeemers is { } present
            ? present switch
            {
                RedeemerList list => [.. list.Value.Select(ToRedeemerInfo)],

                RedeemerMap map => [.. map.Value.Select(kv => new RedeemerInfo(
                    kv.Key.Tag, kv.Key.Index,
                    CborSerializer.Serialize(kv.Value.Data),
                    kv.Value.ExUnits.Mem, kv.Value.ExUnits.Steps))],

                null => throw CborUnionWire.Uninitialized(nameof(Redeemers))
            }
            : [];

    private static RedeemerInfo ToRedeemerInfo(RedeemerEntry entry) =>
        new(entry.Tag, entry.Index, CborSerializer.Serialize(entry.Data), entry.ExUnits.Mem, entry.ExUnits.Steps);

    // The ledger's list decoder keeps the last entry per pointer. GroupBy preserves the wire order of distinct pointers.
    internal static IEnumerable<RedeemerEntry> EffectiveListRedeemers(RedeemerList list) => list.Value.Count > 1
        ? list.Value.GroupBy(entry => (entry.Tag, entry.Index)).Select(group => group.Last())
        : list.Value;

    private static List<RedeemerInfo> EvaluationRedeemers(Redeemers? wire) => wire?.Value is RedeemerList list
        ? [.. EffectiveListRedeemers(list).Select(ToRedeemerInfo)]
        : ExtractRedeemers(wire);

    // ────────────────────── Top-Level: Evaluate All Redeemers ──────────────────────

    /// <summary>
    /// Evaluates all Plutus V1, V2 and V3 redeemers in a transaction. Returns updated evaluation results.
    /// Port of Aiken eval_phase_two.
    /// Scripts run at <paramref name="protocolVersion"/>, by default <see cref="Plutus.VM.EvalTx.Evaluator.LatestProtocolVersion"/>.
    /// Reference scripts are read only from the UTxOs of the body's inputs and reference inputs, as on the ledger; a script on any other UTxO in <paramref name="utxos"/> is not found.
    /// Evaluating a script at a newer unsupported protocol version fails with a wrapped <see cref="NotSupportedException"/>.
    /// Each script is run on its own with <paramref name="budget"/> and fails with a wrapped <see cref="Plutus.Cek.BudgetExceededException"/> when it needs more; without a budget the scripts are measured with no limit.
    /// </summary>
    /// <exception cref="SlotConversionException">A validity bound is outside <paramref name="slotConfig"/>, or there is a bound and no <paramref name="slotConfig"/>.</exception>
    /// <exception cref="NotSupportedException">The transaction contains an address or field that cannot be translated for the script's language.</exception>
    /// <exception cref="TransactionRuleException">A Plutus V3 or later script has bytes after its program (<see cref="TransactionRule.ScriptTrailingBytes"/>); the ledger refuses it.</exception>
    public static IReadOnlyList<Plutus.VM.Models.EvaluationResult> EvaluateTx(
        ConwayTransactionBody body,
        PostAlonzoTransactionWitnessSet witnessSet,
        IReadOnlyList<ResolvedInput> utxos,
        SlotNetworkConfig? slotConfig,
        CostMdls? costModels = null,
        int protocolVersion = Plutus.VM.EvalTx.Evaluator.LatestProtocolVersion,
        Plutus.Types.ExBudget? budget = null)
    {
        ArgumentNullException.ThrowIfNull(utxos);

        // Per-language flat cost array from the provider's protocol params (null → evaluator default).
        static IReadOnlyList<long>? FlatCosts(CborList<long>? costs)
        {
            if (costs is not { } list)
            {
                return null;
            }
            long[] result = new long[list.Count];
            int index = 0;
            foreach (long cost in list)
            {
                result[index++] = cost;
            }
            return result;
        }

        List<RedeemerInfo> redeemers = EvaluationRedeemers(witnessSet.Redeemers);
        if (redeemers.Count == 0)
        {
            return [];
        }

        HashSet<(TxId, ulong)> bodyOutrefs = [.. body.Inputs.Concat(body.ReferenceInputs ?? default).Select(input => (input.TransactionId, input.Index))];
        DataLookupTable lookupTable = DataLookupTable.FromTransaction(witnessSet,
            [.. utxos.Where(utxo => bodyOutrefs.Contains((utxo.Outref.TransactionId, utxo.Outref.Index)))]);

        // Pre-compute sorted collections (shared across all redeemers)
        List<(TransactionInput Input, TransactionOutput Output)> sortedInputs =
            SortAndResolveInputs(body.Inputs, utxos);

        List<(PolicyId PolicyId, TokenBundleMint Bundle)>? sortedMint = SortMint(body.Mint);

        List<Certificate> certificates = body.Certificates?.ToList() ?? [];

        List<(RewardAccount Account, ulong Coin)> sortedWithdrawals = SortWithdrawals(body.Withdrawals?.Value);

        List<ProposalProcedure> proposals = body.ProposalProcedures?.ToList() ?? [];
        List<Voter> sortedVoters = SortVoters(body.VotingProcedures);

        VmPlutusData?[] txInfos = new VmPlutusData?[4];

        List<Plutus.VM.Models.EvaluationResult> results = [];

        foreach (RedeemerInfo redeemer in redeemers)
        {
            // Find script
            (byte[] scriptBytes, int version, VmPlutusData? datum, ScriptHash scriptHash) =
                FindScript(redeemer, sortedInputs, sortedMint, certificates, sortedWithdrawals, sortedVoters, proposals, lookupTable);

            VmPlutusData txInfo = txInfos[version] ??= version == 3
                ? BuildTxInfoV3(body, witnessSet, utxos, slotConfig, redeemers, protocolVersion)
                : BuildLegacyTxInfo(version, body, witnessSet, utxos, slotConfig, sortedInputs, sortedMint, certificates, sortedWithdrawals, redeemers);
            List<VmPlutusData> arguments = version == 3
                ? [BuildScriptContextV3(txInfo, redeemer, sortedInputs, sortedMint, certificates, sortedWithdrawals, sortedVoters, proposals, lookupTable, protocolVersion)]
                : LegacyArguments(version, txInfo, redeemer, datum, sortedInputs, sortedMint, certificates, sortedWithdrawals);

            // Unwrap CBOR bytestring envelope to get raw flat-encoded bytes
            // Cardano scripts are double-CBOR-wrapped: outer bytestring → inner bytestring → flat bytes
            byte[] flatBytes = UnwrapCborByteString(scriptBytes, version);

            // Evaluate
            try
            {
                IReadOnlyList<long>? langCosts = version switch
                {
                    1 => FlatCosts(costModels?.PlutusV1),
                    2 => FlatCosts(costModels?.PlutusV2),
                    _ => FlatCosts(costModels?.PlutusV3),
                };
                Plutus.VM.Models.EvaluationResult result =
                    Plutus.VM.EvalTx.Evaluator.EvaluateScript(flatBytes, arguments, version, protocolVersion, langCosts, budget: budget);

                results.Add(new Plutus.VM.Models.EvaluationResult(
                    redeemer.Tag,
                    redeemer.Index,
                    result.ExUnits));
            }
            catch (Exception ex)
            {
                string tag = PurposeNames[redeemer.Tag];
                string traces = "";
                if (ex is Plutus.Cek.EvaluationException { Traces.Count: > 0 } failed)
                {
                    string recent = string.Join(", ", failed.Traces.TakeLast(3));
                    string escaped = string.Concat(recent.Select(c => char.IsControl(c) || c is '\u2028' or '\u2029' ? string.Create(CultureInfo.InvariantCulture, $"\\u{(int)c:X4}") : new string(c, 1)));
                    traces = $"; traces: {ProviderException.Short(escaped)}";
                }

                throw new InvalidOperationException(
                    $"Script evaluation failed: {tag}:{redeemer.Index} " +
                    $"(script={Convert.ToHexString(scriptHash.AsSpan())}){traces}", ex);
            }
        }

        return results;
    }

    /// <summary>
    /// Unwraps a CBOR bytestring envelope. Cardano Plutus scripts in the witness set
    /// are stored as CBOR bytestrings wrapping the flat-encoded program bytes.
    /// The ledger refuses bytes after the program from Plutus V3 on and keeps them for V1 and V2 (plutus 1.71.0.0, SerialisedScript.hs:261-264).
    /// </summary>
    private static byte[] UnwrapCborByteString(byte[] data, int version)
    {
        CborReader reader = new(data);
        byte[] program = reader.ReadByteStringToArray();
        if (version > 2 && reader.DataAvailable)
        {
            throw new TransactionRuleException(TransactionRule.ScriptTrailingBytes,
                $"A Plutus V{version} script has {reader.Buffer.Length} bytes after its program; the ledger refuses it.");
        }
        return program;
    }
}

/// <summary>
/// Collects scripts and datums from the witness set and UTxO script refs.
/// Port of Aiken DataLookupTable.
/// </summary>
public sealed class DataLookupTable
{
    private readonly Dictionary<ScriptHash, (byte[] ScriptBytes, int Version)> _scripts = [];
    private readonly Dictionary<DatumHash, byte[]> _datums = [];

    /// <summary>
    /// Builds a lookup table from the transaction witness set and resolved UTxOs.
    /// </summary>
    public static DataLookupTable FromTransaction(
        PostAlonzoTransactionWitnessSet witnessSet,
        IReadOnlyList<ResolvedInput> utxos)
    {
        ArgumentNullException.ThrowIfNull(utxos);

        DataLookupTable table = new();

        // Witness set scripts — hash is blake2b-224(version_byte || script_cbor)
        if (witnessSet.PlutusV1Scripts is { } plutusV1Scripts)
        {
            foreach (ReadOnlyMemory<byte> script in plutusV1Scripts)
            {
                ScriptHash hash = new(ScriptExtensions.HashPrefixed(1, script.Span));
                table._scripts[hash] = (script.ToArray(), 1);
            }
        }

        if (witnessSet.PlutusV2Scripts is { } plutusV2Scripts)
        {
            foreach (ReadOnlyMemory<byte> script in plutusV2Scripts)
            {
                ScriptHash hash = new(ScriptExtensions.HashPrefixed(2, script.Span));
                table._scripts[hash] = (script.ToArray(), 2);
            }
        }

        if (witnessSet.PlutusV3Scripts is { } plutusV3Scripts)
        {
            foreach (ReadOnlyMemory<byte> script in plutusV3Scripts)
            {
                ScriptHash hash = new(ScriptExtensions.HashPrefixed(3, script.Span));
                table._scripts[hash] = (script.ToArray(), 3);
            }
        }

        // Witness set datums
        if (witnessSet.PlutusDataSet is { } datums)
        {
            foreach (CodecPlutusData datum in datums)
            {
                byte[] datumBytes = CborSerializer.Serialize(datum);
                DatumHash hash = new(HashUtil.Blake2b256(datumBytes));
                table._datums[hash] = datumBytes;
            }
        }

        // Only Plutus reference scripts can satisfy a redeemer lookup.
        foreach (ResolvedInput utxo in utxos)
        {
            if (utxo.Output is PostAlonzoTransactionOutput { ScriptRef: { } scriptRef }
                && ScriptContextBuilder.ReadScriptReference(scriptRef) is { Language: > 0 } script)
            {
                ScriptHash hash = new(ScriptExtensions.HashPrefixed(script.Language, script.Payload));
                table._scripts[hash] = (script.Payload, script.Language);
            }
        }

        return table;
    }

    /// <summary>
    /// Gets a script by its hash.
    /// </summary>
    public (byte[] ScriptBytes, int Version)? GetScript(ScriptHash scriptHash) =>
        _scripts.TryGetValue(scriptHash, out (byte[] ScriptBytes, int Version) script) ? script : null;

    /// <summary>
    /// Gets a datum by its hash.
    /// </summary>
    public byte[]? GetDatum(DatumHash datumHash) =>
        _datums.TryGetValue(datumHash, out byte[]? datum) ? datum : null;
}

/// <summary>
/// Redeemer tags: 0=Spend, 1=Mint, 2=Cert, 3=Reward, 4=Vote, 5=Propose
/// </summary>
public sealed record RedeemerInfo(int Tag, ulong Index, byte[] DataCbor, ulong ExUnitsMem, ulong ExUnitsSteps);

/// <summary>
/// Comparer for ReadOnlyMemory&lt;byte&gt; that does lexicographic byte comparison.
/// Used for sorting (IComparer) in ScriptContext building.
/// </summary>
internal sealed class ByteMemoryComparer : IComparer<ReadOnlyMemory<byte>>
{
    public static readonly ByteMemoryComparer Instance = new();

    public int Compare(ReadOnlyMemory<byte> x, ReadOnlyMemory<byte> y) => x.Span.SequenceCompareTo(y.Span);
}

/// <summary>
/// Comparer for reward account addresses matching Aiken's sort_reward_accounts:
/// 1. Compare network tag (testnet=0 &lt; mainnet=1)
/// 2. Compare credential type (script &lt; key)
/// 3. Compare credential hash bytes
/// </summary>
internal sealed class RewardAccountComparer : IComparer<ReadOnlyMemory<byte>>
{
    public static readonly RewardAccountComparer Instance = new();

    public int Compare(ReadOnlyMemory<byte> x, ReadOnlyMemory<byte> y)
    {
        ReadOnlySpan<byte> a = x.Span;
        ReadOnlySpan<byte> b = y.Span;

        if (a.Length < 29 || b.Length < 29)
        {
            return a.SequenceCompareTo(b);
        }

        // Network is lower 4 bits of header byte
        int networkA = a[0] & 0x0F;
        int networkB = b[0] & 0x0F;
        if (networkA != networkB)
        {
            return networkA.CompareTo(networkB);
        }

        // Credential type: bit 4 of header — 1=script, 0=key
        // Aiken: script < key (script sorts first)
        bool isScriptA = (a[0] & 0x10) != 0;
        bool isScriptB = (b[0] & 0x10) != 0;
        if (isScriptA != isScriptB)
        {
            return isScriptA ? -1 : 1;
        }

        // Same type: compare hash bytes (1..29)
        return a.Slice(1, 28).SequenceCompareTo(b.Slice(1, 28));
    }
}
