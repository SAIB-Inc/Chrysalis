using System.Buffers;
using System.Linq.Expressions;
using System.Reflection;
using BenchmarkDotNet.Attributes;
using Chrysalis.Codec.Serialization;
using Chrysalis.Codec.Types;
using Chrysalis.Codec.Types.Cardano.Core;
using Chrysalis.Codec.Types.Cardano.Core.Certificates;
using Chrysalis.Codec.Types.Cardano.Core.Common;
using Chrysalis.Codec.Types.Cardano.Core.Governance;
using Chrysalis.Codec.Types.Cardano.Core.Header;
using Chrysalis.Codec.Types.Cardano.Core.Protocol;
using Chrysalis.Codec.Types.Cardano.Core.Scripts;
using Chrysalis.Codec.Types.Cardano.Core.Transaction;
using Chrysalis.Codec.Types.Cardano.Core.TransactionWitness;
using SAIB.Cbor.Serialization;
using PlutusAddress = Chrysalis.Codec.Types.Plutus.Address.Address;
using PlutusKey = Chrysalis.Codec.Types.Plutus.Address.VerificationKey;
using PlutusScript = Chrysalis.Codec.Types.Plutus.Address.Script;

namespace Chrysalis.Benchmarks;

[MemoryDiagnoser]
public class UnionBench
{
    private Func<int> _read = null!, _switch = null!, _construct = null!, _nested = null!;
    private Func<int> _readSecond = null!, _switchSecond = null!, _constructSecond = null!, _nestedSecond = null!;
    private Func<int> _readThird = null!, _switchThird = null!, _constructThird = null!, _nestedThird = null!;
    private Func<int> _readFourth = null!, _switchFourth = null!, _constructFourth = null!, _nestedFourth = null!;
    private Func<int> _readFifth = null!, _switchFifth = null!, _constructFifth = null!, _nestedFifth = null!;

    internal readonly record struct NestedSpec(
        Type ParentType,
        string PropertyName,
        Type? ListItemUnionType,
        ReadOnlyMemory<byte>[] Inputs);

    [GlobalSetup]
    public void Setup()
    {
        byte[] hash28 = [.. Enumerable.Range(1, 28).Select(static i => (byte)i)];
        byte[] hash29 = [0xE1, .. hash28];
        byte[] hash32 = [.. Enumerable.Range(1, 32).Select(static i => (byte)i)];

        ReadOnlyMemory<byte> nonce0 = Encode(static w => { w.WriteBeginArray(1); w.WriteInt32(0); });
        ReadOnlyMemory<byte> nonce1 = Encode(w => { w.WriteBeginArray(2); w.WriteInt32(1); w.WriteByteString(hash32); });

        static void WritePot(CborWriter w) => w.WriteUInt64(5_000_000);
        void WriteCreds(CborWriter w)
        {
            w.WriteBeginMap(16);
            byte[] credHash = [.. hash28];
            for (int i = 0; i < 16; i++)
            {
                credHash[0] = (byte)(i + 1);
                w.WriteBeginArray(2);
                w.WriteInt32(0);
                w.WriteByteString(credHash);
                w.WriteInt64(1_000L + i);
            }
        }
        ReadOnlyMemory<byte> targetPot = Encode(WritePot);
        ReadOnlyMemory<byte> targetCreds = Encode(WriteCreds);

        static void WriteRelayAddr(CborWriter w) { w.WriteBeginArray(4); w.WriteInt32(0); w.WriteInt32(3001); w.WriteByteString([127, 0, 0, 1]); w.WriteNull(); }
        static void WriteRelayHost(CborWriter w) { w.WriteBeginArray(3); w.WriteInt32(1); w.WriteInt32(3001); w.WriteString("relay.example.com"); }
        static void WriteRelayMulti(CborWriter w) { w.WriteBeginArray(2); w.WriteInt32(2); w.WriteString("pool.example.com"); }
        ReadOnlyMemory<byte> relayAddr = Encode(WriteRelayAddr);
        ReadOnlyMemory<byte> relayHost = Encode(WriteRelayHost);
        ReadOnlyMemory<byte> relayMulti = Encode(WriteRelayMulti);

        void WriteDRepKey(CborWriter w) { w.WriteBeginArray(2); w.WriteInt32(0); w.WriteByteString(hash28); }
        void WriteDRepScript(CborWriter w) { w.WriteBeginArray(2); w.WriteInt32(1); w.WriteByteString(hash28); }
        static void WriteDRepAbstain(CborWriter w) { w.WriteBeginArray(1); w.WriteInt32(2); }
        static void WriteDRepNoConf(CborWriter w) { w.WriteBeginArray(1); w.WriteInt32(3); }
        ReadOnlyMemory<byte> drepKey = Encode(WriteDRepKey);
        ReadOnlyMemory<byte> drepScript = Encode(WriteDRepScript);
        ReadOnlyMemory<byte> drepAbstain = Encode(WriteDRepAbstain);
        ReadOnlyMemory<byte> drepNoConf = Encode(WriteDRepNoConf);

        static void WritePpBabbage(CborWriter w) { w.WriteBeginMap(1); w.WriteInt32(14); w.WriteBeginArray(2); w.WriteUInt64(8); w.WriteUInt64(0); }
        static void WritePpConway(CborWriter w) { w.WriteBeginMap(1); w.WriteInt32(27); w.WriteUInt64(1); }
        ReadOnlyMemory<byte> ppBabbage = Encode(WritePpBabbage);
        ReadOnlyMemory<byte> ppConway = Encode(WritePpConway);

        ReadOnlyMemory<byte> mirPot = Encode(static w => { w.WriteBeginArray(2); w.WriteInt32(0); WritePot(w); });
        ReadOnlyMemory<byte> mirCreds = Encode(w => { w.WriteBeginArray(2); w.WriteInt32(1); WriteCreds(w); });
        ReadOnlyMemory<byte> poolReg = Encode(w =>
        {
            w.WriteBeginArray(10); w.WriteInt32(3); w.WriteByteString(hash28); w.WriteByteString(hash32);
            w.WriteUInt64(500_000_000); w.WriteUInt64(340_000_000);
            w.WriteSemanticTag(30); w.WriteBeginArray(2); w.WriteUInt64(1); w.WriteUInt64(100);
            w.WriteByteString(hash29); w.WriteBeginArray(0); w.WriteBeginArray(3);
            WriteRelayAddr(w); WriteRelayHost(w); WriteRelayMulti(w); w.WriteNull();
        });
        ReadOnlyMemory<byte>[] voteCerts =
        [
            EncodeVote(WriteDRepKey, hash28), EncodeVote(WriteDRepScript, hash28),
            EncodeVote(WriteDRepAbstain, hash28), EncodeVote(WriteDRepNoConf, hash28)
        ];
        ReadOnlyMemory<byte>[] paramChanges = [EncodeParamChange(WritePpBabbage), EncodeParamChange(WritePpConway)];

        Type nonceType = ResolveUnion(typeof(NonceWithHash), "Nonce");
        Type targetType = typeof(MoveInstantaneousReward).GetProperty(nameof(MoveInstantaneousReward.Target))!.PropertyType;
        PropertyInfo relaysProp = typeof(PoolRegistration).GetProperty(nameof(PoolRegistration.Relays))!;
        Type relayType = relaysProp.PropertyType.GetGenericArguments()[0];
        Type drepType = typeof(VoteDelegCert).GetProperty(nameof(VoteDelegCert.DRep))!.PropertyType;
        Type ppType = typeof(ParameterChangeAction).GetProperty(nameof(ParameterChangeAction.ProtocolParamUpdate))!.PropertyType;

        (_read, _switch, _construct) = BuildDirectAll(
        [
            (nonceType, [(typeof(NonceWithoutHash), nonce0), (typeof(NonceWithHash), nonce1)]),
            (targetType, [(typeof(OtherAccountingPot), targetPot), (typeof(StakeCredentials), targetCreds)]),
            (relayType, [(typeof(SingleHostAddr), relayAddr), (typeof(SingleHostName), relayHost), (typeof(MultiHostName), relayMulti)]),
            (drepType, [(typeof(DRepAddrKeyHash), drepKey), (typeof(DRepScriptHash), drepScript), (typeof(Abstain), drepAbstain), (typeof(DRepNoConfidence), drepNoConf)]),
            (ppType, [(typeof(BabbageProtocolParamUpdate), ppBabbage), (typeof(ConwayProtocolParamUpdate), ppConway)])
        ]);
        _nested = BuildNestedAll(
        [
            new(typeof(MoveInstantaneousReward), nameof(MoveInstantaneousReward.Target), null, [mirPot, mirCreds]),
            new(typeof(PoolRegistration), nameof(PoolRegistration.Relays), relayType, [poolReg]),
            new(typeof(VoteDelegCert), nameof(VoteDelegCert.DRep), null, voteCerts),
            new(typeof(ParameterChangeAction), nameof(ParameterChangeAction.ProtocolParamUpdate), null, paramChanges)
        ]);
        SetupSecondFamily(hash28, hash29, hash32, voteCerts[0], paramChanges[0]);
        SetupThirdFamily(hash28, hash29, hash32);
        SetupFourthFamily();
        SetupFifthFamily(hash29, hash32);
    }

    [Benchmark] public int ReadFirstFamily() => _read();
    [Benchmark] public int SwitchFirstFamily() => _switch();
    [Benchmark] public int ConstructFirstFamily() => _construct();
    [Benchmark] public int NestedFirstFamily() => _nested();

    [Benchmark] public int ReadSecondFamily() => _readSecond();
    [Benchmark] public int SwitchSecondFamily() => _switchSecond();
    [Benchmark] public int ConstructSecondFamily() => _constructSecond();
    [Benchmark] public int NestedSecondFamily() => _nestedSecond();

    [Benchmark] public int ReadThirdFamily() => _readThird();
    [Benchmark] public int SwitchThirdFamily() => _switchThird();
    [Benchmark] public int ConstructThirdFamily() => _constructThird();
    [Benchmark] public int NestedThirdFamily() => _nestedThird();

    [Benchmark] public int ReadFourthFamily() => _readFourth();
    [Benchmark] public int SwitchFourthFamily() => _switchFourth();
    [Benchmark] public int ConstructFourthFamily() => _constructFourth();
    [Benchmark] public int NestedFourthFamily() => _nestedFourth();
    [Benchmark] public int ReadFifthFamily() => _readFifth();
    [Benchmark] public int SwitchFifthFamily() => _switchFifth();
    [Benchmark] public int ConstructFifthFamily() => _constructFifth();
    [Benchmark] public int NestedFifthFamily() => _nestedFifth();

    internal static Type ResolveUnion(Type caseType, string name, string? legacyName = null) => caseType.Assembly.GetType($"{caseType.Namespace}.{name}")
        ?? caseType.Assembly.GetType($"{caseType.Namespace}.{legacyName ?? $"I{name}"}")!;

    private void SetupSecondFamily(byte[] hash28, byte[] hash29, byte[] hash32, ReadOnlyMemory<byte> voteCert, ReadOnlyMemory<byte> paramChange)
    {
        void WriteKey(CborWriter w) { w.WriteBeginArray(2); w.WriteInt32(0); w.WriteByteString(hash28); }
        static void WriteMetadata(CborWriter w) { w.WriteBeginMap(1); w.WriteInt32(1); w.WriteString("a"); }
        ReadOnlyMemory<byte> stakeReg = Encode(w => { w.WriteBeginArray(2); w.WriteInt32(0); WriteKey(w); });
        ReadOnlyMemory<byte> stakeDeleg = Encode(w => { w.WriteBeginArray(3); w.WriteInt32(2); WriteKey(w); w.WriteByteString(hash28); });
        ReadOnlyMemory<byte> poolRetire = Encode(w => { w.WriteBeginArray(3); w.WriteInt32(4); w.WriteByteString(hash28); w.WriteInt32(300); });
        ReadOnlyMemory<byte> info = Encode(w => { w.WriteBeginArray(1); w.WriteInt32(6); });
        ReadOnlyMemory<byte> noConfidence = Encode(w => { w.WriteBeginArray(2); w.WriteInt32(3); w.WriteNull(); });
        ReadOnlyMemory<byte> nativeKey = Encode(WriteKey);
        ReadOnlyMemory<byte> multiSig = Encode(w => { w.WriteBeginArray(2); w.WriteInt32(0); w.BufferWriter.Write(nativeKey.Span); });
        ReadOnlyMemory<byte> plutusV3 = Encode(w => { w.WriteBeginArray(2); w.WriteInt32(3); w.WriteByteString([1, 2, 3, 4]); });
        ReadOnlyMemory<byte> before = Encode(w => { w.WriteBeginArray(2); w.WriteInt32(4); w.WriteInt32(100); });
        ReadOnlyMemory<byte> all = Encode(w => { w.WriteBeginArray(2); w.WriteInt32(1); w.WriteBeginArray(2); w.BufferWriter.Write(nativeKey.Span); w.BufferWriter.Write(before.Span); });
        ReadOnlyMemory<byte> metaMap = Encode(WriteMetadata);
        ReadOnlyMemory<byte> metaList = Encode(w => { w.WriteBeginArray(2); w.WriteInt32(1); w.WriteInt32(2); });
        ReadOnlyMemory<byte> metaBytes = Encode(w => w.WriteByteString([1, 2, 3, 4]));
        ReadOnlyMemory<byte> metaText = Encode(w => w.WriteString("hello"));
        ReadOnlyMemory<byte> metaNegative = Encode(w => w.WriteInt32(-5)), metaPositive = Encode(w => w.WriteInt32(5));
        ReadOnlyMemory<byte> negative = Encode(w => w.WriteInt32(-1_000)), positive = Encode(w => w.WriteInt32(1_000));
        ReadOnlyMemory<byte> taggedAux = Encode(w => { w.WriteSemanticTag(259); w.WriteBeginMap(1); w.WriteInt32(0); w.BufferWriter.Write(metaMap.Span); });
        ReadOnlyMemory<byte> shelleyMa = Encode(w => { w.WriteBeginArray(2); w.BufferWriter.Write(metaMap.Span); w.WriteBeginArray(0); });
        ReadOnlyMemory<byte> proposal = Encode(w =>
        {
            w.WriteBeginArray(4); w.WriteInt32(100_000_000); w.WriteByteString(hash29); w.BufferWriter.Write(paramChange.Span);
            w.WriteBeginArray(2); w.WriteString("a"); w.WriteByteString(hash32);
        });

        Type certificateType = ResolveUnion(typeof(StakeRegistration), "Certificate");
        Type actionType = ResolveUnion(typeof(InfoAction), "GovAction");
        Type scriptType = ResolveUnion(typeof(MultiSigScript), "Script");
        Type nativeType = ResolveUnion(typeof(ScriptPubKey), "NativeScript");
        Type metadatumType = ResolveUnion(typeof(MetadatumMap), "TransactionMetadatum");
        Type metadatumIntType = ResolveUnion(typeof(MetadatumIntLong), "MetadatumInt");
        Type auxiliaryType = ResolveUnion(typeof(Metadata), "AuxiliaryData");
        (_readSecond, _switchSecond, _constructSecond) = BuildDirectAll(
        [
            (certificateType, [(typeof(StakeRegistration), stakeReg), (typeof(StakeDelegation), stakeDeleg), (typeof(PoolRetirement), poolRetire), (typeof(VoteDelegCert), voteCert)]),
            (actionType, [(typeof(InfoAction), info), (typeof(NoConfidence), noConfidence), (typeof(ParameterChangeAction), paramChange)]),
            (scriptType, [(typeof(MultiSigScript), multiSig), (typeof(PlutusV3Script), plutusV3)]),
            (nativeType, [(typeof(ScriptPubKey), nativeKey), (typeof(InvalidBefore), before), (typeof(ScriptAll), all)]),
            (metadatumType, [(typeof(MetadatumMap), metaMap), (typeof(MetadatumList), metaList), (typeof(MetadatumBytes), metaBytes), (typeof(MetadatumText), metaText), (typeof(MetadatumIntLong), metaNegative), (typeof(MetadatumIntUlong), metaPositive)]),
            (metadatumIntType, [(typeof(MetadatumIntLong), negative), (typeof(MetadatumIntUlong), positive)]),
            (auxiliaryType, [(typeof(PostAlonzoAuxiliaryDataMap), taggedAux), (typeof(Metadata), metaMap), (typeof(ShelleyMaAuxiliaryData), shelleyMa)])
        ]);
        _nestedSecond = BuildNestedAll(
        [
            new(typeof(ProposalProcedure), nameof(ProposalProcedure.GovAction), null, [proposal]),
            new(typeof(MultiSigScript), nameof(MultiSigScript.NativeScript), null, [multiSig]),
            new(typeof(ScriptAll), nameof(ScriptAll.Scripts), nativeType, [all])
        ]);
    }

    private void SetupThirdFamily(byte[] hash28, byte[] hash29, byte[] hash32)
    {
        byte[] lovelace = Convert.FromHexString("1A001E8480");
        byte[] multiAsset = [0x82, .. lovelace, 0xA1, 0x58, 28, .. hash28, 0xA1, 0x41, 0x61, 5];
        byte[] datumHash = [0x82, 0, 0x58, 32, .. hash32];
        byte[] inlineDatum = Convert.FromHexString("8201D81843D87980");
        byte[] redeemerList = Convert.FromHexString("8184000000821903E81907D0");
        byte[] redeemerMap = Convert.FromHexString("A18200008200821903E81907D0");
        (_readThird, _switchThird, _constructThird) = BuildDirectAll(
        [
            (ResolveUnion(typeof(Lovelace), "OutputValue", "IValue"), [(typeof(Lovelace), lovelace), (typeof(LovelaceWithMultiAsset), multiAsset)]),
            (ResolveUnion(typeof(DatumHashOption), "DatumOption"), [(typeof(DatumHashOption), datumHash), (typeof(InlineDatumOption), inlineDatum)]),
            (ResolveUnion(typeof(RedeemerList), "Redeemers"), [(typeof(RedeemerList), redeemerList), (typeof(RedeemerMap), redeemerMap)])
        ]);
        _nestedThird = BuildNestedAll(
        [
            new(typeof(PostAlonzoTransactionOutput), nameof(PostAlonzoTransactionOutput.Amount), null, [(byte[])[0xA2, 0, 0x58, 29, .. hash29, 1, .. lovelace]]),
            new(typeof(AlonzoTransactionOutput), nameof(AlonzoTransactionOutput.Amount), null, [(byte[])[0x83, 0x58, 29, .. hash29, .. multiAsset, 0xF6]])
        ]);
    }

    private void SetupFourthFamily()
    {
        const string hash = "AABBCCDDAABBCCDDAABBCCDDAABBCCDDAABBCCDDAABBCCDDAABBCCDD";
        byte[] constructor = Convert.FromHexString("D8799F0102FF"), map = Convert.FromHexString("A10102");
        byte[] payment = Convert.FromHexString("D8799F581C" + hash + "FF");
        (Type, ReadOnlyMemory<byte>)[] integers =
        [
            (typeof(PlutusUint64), Convert.FromHexString("1A001E8480")), (typeof(PlutusInt64), Convert.FromHexString("3903E7")),
            (typeof(PlutusBigUint), Convert.FromHexString("C249010000000000000000")), (typeof(PlutusBigNint), Convert.FromHexString("C349010000000000000000"))
        ];
        Type data = ResolveUnion(typeof(PlutusConstr), "PlutusData");
        (_readFourth, _switchFourth, _constructFourth) = BuildDirectAll(
        [
            (data, [(typeof(PlutusConstr), constructor), (typeof(PlutusMap), map), (typeof(PlutusList), new byte[] { 0x9F, 1, 2, 0xFF }), .. integers, (typeof(PlutusBoundedBytes), new byte[] { 0x44, 1, 2, 3, 4 })]),
            (ResolveUnion(typeof(PlutusUint64), "PlutusBigInt"), integers),
            (ResolveUnion(typeof(PlutusFalse), "PlutusBool"), [(typeof(PlutusFalse), Convert.FromHexString("D87980")), (typeof(PlutusTrue), Convert.FromHexString("D87A80"))]),
            (ResolveUnion(typeof(CborInt), "CborPrimitive"),
             [(typeof(CborInt), Convert.FromHexString("182A")), (typeof(CborLong), Convert.FromHexString("1A80000000")),
              (typeof(CborULong), Convert.FromHexString("1BFFFFFFFFFFFFFFFF")), (typeof(CborString), Convert.FromHexString("6161")),
              (typeof(CborBytes), Convert.FromHexString("4101")), (typeof(CborBool), Convert.FromHexString("F5")),
              (typeof(CborDouble), Convert.FromHexString("FB3FF8000000000000")), (typeof(CborArray), Convert.FromHexString("8101")), (typeof(CborMap), map)]),
            (ResolveUnion(typeof(PlutusKey), "Credential"), [(typeof(PlutusKey), payment), (typeof(PlutusScript), Convert.FromHexString("D87A9F581C" + hash + "FF"))])
        ]);
        _nestedFourth = BuildNestedAll(
        [
            new(typeof(RedeemerEntry), nameof(RedeemerEntry.Data), null, [Convert.FromHexString("840000D8799F0102FF821903E81907D0")]),
            new(typeof(PlutusConstr), nameof(PlutusConstr.Fields), data, [constructor]),
            new(typeof(PlutusAddress), nameof(PlutusAddress.PaymentCredential), null, [(byte[])[0xD8, 0x79, 0x9F, .. payment, 0xD8, 0x7A, 0x80, 0xFF]])
        ]);
    }

    private void SetupFifthFamily(byte[] hash29, byte[] hash32)
    {
        string h29 = Convert.ToHexString(hash29), h32 = Convert.ToHexString(hash32);
        byte[] list = Convert.FromHexString($"82581D{h29}1A001E8480"), map = Convert.FromHexString($"A200581D{h29}011A001E8480");
        byte[] alonzoHeader = Convert.FromHexString($"8F0000F65820{h32}5820{h32}824040824040005820{h32}5820{h32}0000400900");
        byte[] babbageHeader = Convert.FromHexString($"8A0000F65820{h32}5820{h32}824040005820{h32}845820{h32}000040820900");
        byte[] body = Convert.FromHexString("A3008001800200"), postWitnesses = Convert.FromHexString("A10080");
        byte[] modern = [0x84, .. body, .. postWitnesses, 0xF5, 0xF6], legacy = [0x83, .. body, .. postWitnesses, 0xF6];
        Type outputs = ResolveUnion(typeof(AlonzoTransactionOutput), "TransactionOutput");
        Type bodies = ResolveUnion(typeof(ConwayTransactionBody), "TransactionBody");
        Type headers = ResolveUnion(typeof(AlonzoHeaderBody), "BlockHeaderBody");
        Type witnesses = ResolveUnion(typeof(PostAlonzoTransactionWitnessSet), "TransactionWitnessSet");
        Type transactions = ResolveUnion(typeof(PostMaryTransaction), "Transaction");
        (Type UnionType, (Type CaseType, ReadOnlyMemory<byte> Wire)[] Vectors)[] cases =
        [
            (outputs, [(typeof(AlonzoTransactionOutput), list), (typeof(PostAlonzoTransactionOutput), map)]),
            (bodies, [(typeof(ConwayTransactionBody), body), (typeof(BabbageTransactionBody), Convert.FromHexString("A50080018002000682A0001280")),
                (typeof(AlonzoTransactionBody), Convert.FromHexString("A40080018002000682A000"))]),
            (headers, [(typeof(AlonzoHeaderBody), alonzoHeader), (typeof(BabbageHeaderBody), babbageHeader)]),
            (witnesses, [(typeof(PostAlonzoTransactionWitnessSet), postWitnesses), (typeof(AlonzoTransactionWitnessSet), Convert.FromHexString("A10180"))]),
            (transactions, [(typeof(PostMaryTransaction), modern), (typeof(AllegraTransaction), legacy), (typeof(ShelleyTransaction), legacy)])
        ];
        _readFifth = BuildReadAll([.. cases.Take(3).Select(group => (group.UnionType, group.Vectors.Select(item => item.Wire).ToArray())),
            (witnesses, [postWitnesses])]);
        _switchFifth = BuildSwitchCases(cases);
        _constructFifth = BuildConstructAll(cases);
        _nestedFifth = BuildNestedAll(
        [
            new(typeof(BlockHeader), nameof(BlockHeader.HeaderBody), null, [(byte[])[0x82, .. alonzoHeader, 0x40], (byte[])[0x82, .. babbageHeader, 0x40]]),
            new(typeof(PostMaryTransaction), nameof(PostMaryTransaction.Body), null, [modern]),
            new(typeof(PostMaryTransaction), nameof(PostMaryTransaction.Witnesses), null, [modern]),
            new(typeof(ConwayTransactionBody), nameof(ConwayTransactionBody.Outputs), outputs, [(byte[])[0xA3, 0, 0x80, 1, 0x82, .. list, .. map, 2, 0]])
        ]);
    }

    internal static (Func<int> Read, Func<int> Switch, Func<int> Construct) BuildDirectAll(
        (Type UnionType, (Type CaseType, ReadOnlyMemory<byte> Wire)[] Vectors)[] groups)
    {
        (Type UnionType, ReadOnlyMemory<byte>[] Inputs)[] inputs = [.. groups.Select(g => (g.UnionType, g.Vectors.Select(c => c.Wire).ToArray()))];
        return (BuildReadAll(inputs), BuildSwitchAll(inputs), BuildConstructAll(groups));
    }

    private static byte[] Encode(Action<CborWriter> write)
    {
        ArrayBufferWriter<byte> buffer = new();
        write(new CborWriter(buffer));
        return buffer.WrittenSpan.ToArray();
    }

    private static byte[] EncodeVote(Action<CborWriter> writeDRep, byte[] hash28) => Encode(w =>
    {
        w.WriteBeginArray(3); w.WriteInt32(9); w.WriteBeginArray(2); w.WriteInt32(0); w.WriteByteString(hash28); writeDRep(w);
    });

    private static byte[] EncodeParamChange(Action<CborWriter> writePp) => Encode(w =>
    {
        w.WriteBeginArray(4); w.WriteInt32(0); w.WriteNull(); writePp(w); w.WriteNull();
    });

    private static PropertyInfo ResolveRawProp(Type type) =>
        type.GetProperty("Raw") ?? typeof(ICborType).GetProperty(nameof(ICborType.Raw))!;

    private static MethodInfo ResolveReadMethod(Type type) =>
        type.GetMethod("Read", BindingFlags.Public | BindingFlags.Static, [typeof(ReadOnlyMemory<byte>), typeof(int).MakeByRefType()])!;

    private static Type[] DiscoverCaseTypes(Type unionType) =>
        [.. (ModelGraph.IsOfficialUnion(unionType)
                ? unionType.GetConstructors().Where(static c => c.GetParameters().Length == 1).Select(static c => c.GetParameters()[0].ParameterType)
                : unionType.Assembly.GetTypes().Where(t => !t.IsInterface && !t.IsAbstract && !t.IsGenericTypeDefinition && unionType.IsAssignableFrom(t)))
            .OrderBy(static t => t.FullName, StringComparer.Ordinal)];

#if !CHRYSALIS_PINNED_HARNESS && !CHRYSALIS_NO_DIJKSTRA
    // TransactionBody, BlockHeaderBody, TransactionWitnessSet and TransactionOutput as a caller switches them, on the case types, which the compiler lowers to one TryGetValue per case; a case left out is the error CS8509, so these lists cannot drift. Any other union is switched below.
    private static int SwitchLength(TransactionBody union) => union switch { ConwayTransactionBody conway => conway.Raw.Length, BabbageTransactionBody babbage => babbage.Raw.Length, AlonzoTransactionBody alonzo => alonzo.Raw.Length, Chrysalis.Codec.Types.Cardano.Core.Byron.ByronTx byron => byron.Raw.Length, DijkstraTransactionBody dijkstra => dijkstra.Raw.Length, null => 0 };

    private static int SwitchLength(BlockHeaderBody union) => union switch { AlonzoHeaderBody alonzo => alonzo.Raw.Length, BabbageHeaderBody babbage => babbage.Raw.Length, null => 0 };

    private static int SwitchLength(TransactionWitnessSet union) => union switch { PostAlonzoTransactionWitnessSet postAlonzo => postAlonzo.Raw.Length, AlonzoTransactionWitnessSet alonzo => alonzo.Raw.Length, DijkstraTransactionWitnessSet dijkstra => dijkstra.Raw.Length, null => 0 };

    private static int SwitchLength(TransactionOutput union) => union switch { PostAlonzoTransactionOutput postAlonzo => postAlonzo.Raw.Length, AlonzoTransactionOutput alonzo => alonzo.Raw.Length, Chrysalis.Codec.Types.Cardano.Core.Byron.ByronTxOut byron => byron.Raw.Length, null => 0 };
#endif

    private static BlockExpression BuildSwitchExpr(Type unionType, Expression unionExpr)
    {
#if !CHRYSALIS_PINNED_HARNESS && !CHRYSALIS_NO_DIJKSTRA
        if (typeof(UnionBench).GetMethod(nameof(SwitchLength), BindingFlags.NonPublic | BindingFlags.Static, [unionType]) is { } compiled)
        {
            return Expression.Block(Expression.Call(compiled, unionExpr));
        }
#endif

        // A keyword union is switched on its Value, as the compiler lowers a switch; a legacy union is its own value.
        bool official = ModelGraph.IsOfficialUnion(unionType);
        ParameterExpression unionLocal = Expression.Variable(official ? typeof(object) : unionType, "u");
        Type[] cases = DiscoverCaseTypes(unionType);
        Expression chain = Expression.Constant(0);
        for (int i = cases.Length - 1; i >= 0; i--)
        {
            Type caseType = cases[i];
            Expression len = Expression.Property(Expression.Property(Expression.Convert(unionLocal, caseType), ResolveRawProp(caseType)), nameof(ReadOnlyMemory<>.Length));
            chain = Expression.Condition(Expression.TypeIs(unionLocal, caseType), len, chain);
        }
        return Expression.Block([unionLocal], Expression.Assign(unionLocal, official ? Expression.Property(unionExpr, "Value") : unionExpr), chain);
    }

    private static int SwitchRawList<TUnion>(ReadOnlyMemory<byte> raw, Func<TUnion, int> switchOne)
    {
        int sum = 0;
        CborListEnumerator<TUnion> enumerator = new(raw);
        while (enumerator.MoveNext()) { sum = unchecked(sum + switchOne(enumerator.Current)); }
        return sum;
    }

    internal static Func<int> BuildReadAll((Type UnionType, ReadOnlyMemory<byte>[] Inputs)[] groups)
    {
        ParameterExpression sum = Expression.Variable(typeof(int), "sum");
        ParameterExpression consumed = Expression.Variable(typeof(int), "consumed");
        List<ParameterExpression> locals = [sum, consumed];
        List<Expression> body = [Expression.Assign(sum, Expression.Constant(0))];
        for (int g = 0; g < groups.Length; g++)
        {
            (Type unionType, ReadOnlyMemory<byte>[] inputs) = groups[g];
            MethodInfo readMethod = ResolveReadMethod(unionType);
            PropertyInfo rawProp = ResolveRawProp(unionType);
            ParameterExpression unionVar = Expression.Variable(unionType, "u" + g);
            locals.Add(unionVar);
            foreach (ReadOnlyMemory<byte> input in inputs)
            {
                body.Add(Expression.Assign(unionVar, Expression.Call(readMethod, Expression.Constant(input), consumed)));
                body.Add(Expression.AddAssign(sum, Expression.Property(Expression.Property(unionVar, rawProp), nameof(ReadOnlyMemory<>.Length))));
                body.Add(Expression.AddAssign(sum, consumed));
            }
        }
        body.Add(sum);
        return Expression.Lambda<Func<int>>(Expression.Block(locals, body)).Compile();
    }

    internal static Func<int> BuildSwitchAll((Type UnionType, ReadOnlyMemory<byte>[] Inputs)[] groups)
    {
        ParameterExpression sum = Expression.Variable(typeof(int), "sum");
        List<Expression> body = [Expression.Assign(sum, Expression.Constant(0))];
        foreach ((Type unionType, ReadOnlyMemory<byte>[] inputs) in groups)
        {
            MethodInfo readMethod = ResolveReadMethod(unionType);
            Array values = Array.CreateInstance(unionType, inputs.Length);
            for (int i = 0; i < inputs.Length; i++) { values.SetValue(readMethod.Invoke(null, [inputs[i], 0])!, i); }
            ConstantExpression arrExpr = Expression.Constant(values, unionType.MakeArrayType());
            for (int i = 0; i < inputs.Length; i++)
            {
                body.Add(Expression.AddAssign(sum, BuildSwitchExpr(unionType, Expression.ArrayIndex(arrExpr, Expression.Constant(i)))));
            }
        }
        body.Add(sum);
        return Expression.Lambda<Func<int>>(Expression.Block([sum], body)).Compile();
    }

    private static Func<int> BuildSwitchCases((Type UnionType, (Type CaseType, ReadOnlyMemory<byte> Wire)[] Vectors)[] groups)
    {
        ParameterExpression sum = Expression.Variable(typeof(int), "sum");
        List<Expression> steps = [Expression.Assign(sum, Expression.Constant(0))];
        foreach ((Type unionType, (Type CaseType, ReadOnlyMemory<byte> Wire)[] cases) in groups)
        {
            PropertyInfo? value = ModelGraph.IsOfficialUnion(unionType) ? unionType.GetProperty("Value")! : null;
            Array held = Array.CreateInstance(unionType, cases.Length);
            ConstantExpression array = Expression.Constant(held, unionType.MakeArrayType());
            for (int i = 0; i < cases.Length; i++)
            {
                (Type caseType, ReadOnlyMemory<byte> wire) = cases[i];
                object decoded = ResolveReadMethod(caseType).Invoke(null, [wire, 0])!;
                object union = value is null ? decoded : unionType.GetConstructor([caseType])!.Invoke([decoded]);
                object? @case = value is null ? union : value.GetValue(union);
                if (@case?.GetType() != caseType) { throw new InvalidDataException($"{unionType.Name} did not hold {caseType.Name}."); }
                held.SetValue(union, i);
                steps.Add(Expression.AddAssign(sum, BuildSwitchExpr(unionType, Expression.ArrayIndex(array, Expression.Constant(i)))));
            }
        }
        steps.Add(sum);
        return Expression.Lambda<Func<int>>(Expression.Block([sum], steps)).Compile();
    }

    internal static Func<int> BuildConstructAll((Type UnionType, (Type CaseType, ReadOnlyMemory<byte> Wire)[] Vectors)[] groups)
    {
        ParameterExpression sum = Expression.Variable(typeof(int), "sum");
        List<ParameterExpression> locals = [sum];
        List<Expression> body = [Expression.Assign(sum, Expression.Constant(0))];
        for (int g = 0; g < groups.Length; g++)
        {
            (Type unionType, (Type CaseType, ReadOnlyMemory<byte> Wire)[] cases) = groups[g];
            bool official = ModelGraph.IsOfficialUnion(unionType);
            PropertyInfo rawProp = ResolveRawProp(unionType);
            ParameterExpression unionVar = Expression.Variable(unionType, "u" + g);
            locals.Add(unionVar);
            foreach ((Type caseType, ReadOnlyMemory<byte> wire) in cases)
            {
                Array caseArr = Array.CreateInstance(caseType, 1);
                caseArr.SetValue(ResolveReadMethod(caseType).Invoke(null, [wire, 0])!, 0);
                Expression caseExpr = Expression.ArrayIndex(Expression.Constant(caseArr, caseType.MakeArrayType()), Expression.Constant(0));
                Expression constructed = official ? Expression.New(unionType.GetConstructor([caseType])!, caseExpr) : Expression.Convert(caseExpr, unionType);
                body.Add(Expression.Assign(unionVar, constructed));
                body.Add(Expression.AddAssign(sum, Expression.Property(Expression.Property(unionVar, rawProp), nameof(ReadOnlyMemory<>.Length))));
            }
        }
        body.Add(sum);
        return Expression.Lambda<Func<int>>(Expression.Block(locals, body)).Compile();
    }

    internal static Func<int> BuildNestedAll(NestedSpec[] specs)
    {
        ParameterExpression sum = Expression.Variable(typeof(int), "sum");
        ParameterExpression consumed = Expression.Variable(typeof(int), "consumed");
        List<ParameterExpression> locals = [sum, consumed];
        List<Expression> body = [Expression.Assign(sum, Expression.Constant(0))];
        for (int s = 0; s < specs.Length; s++)
        {
            NestedSpec spec = specs[s];
            MethodInfo readParent = ResolveReadMethod(spec.ParentType);
            PropertyInfo prop = spec.ParentType.GetProperty(spec.PropertyName)!;
            _ = prop.GetValue(readParent.Invoke(null, [spec.Inputs[0], 0])!);
            ParameterExpression parentVar = Expression.Variable(spec.ParentType, "p" + s);
            locals.Add(parentVar);
            if (spec.ListItemUnionType is Type itemUnionType)
            {
                ParameterExpression listVar = Expression.Variable(prop.PropertyType, "l" + s);
                locals.Add(listVar);
                ParameterExpression itemParam = Expression.Parameter(itemUnionType, "item");
                Type funcType = typeof(Func<,>).MakeGenericType(itemUnionType, typeof(int));
                Delegate switchOne = Expression.Lambda(funcType, BuildSwitchExpr(itemUnionType, itemParam), itemParam).Compile();
                PropertyInfo listRawProp = ResolveRawProp(prop.PropertyType);
                MethodInfo switchList = typeof(UnionBench).GetMethod(nameof(SwitchRawList), BindingFlags.NonPublic | BindingFlags.Static)!
                    .MakeGenericMethod(itemUnionType);
                foreach (ReadOnlyMemory<byte> input in spec.Inputs)
                {
                    body.Add(Expression.Assign(parentVar, Expression.Call(readParent, Expression.Constant(input), consumed)));
                    body.Add(Expression.Assign(listVar, Expression.Property(parentVar, prop)));
                    body.Add(Expression.AddAssign(sum, Expression.Call(switchList, Expression.Property(listVar, listRawProp), Expression.Constant(switchOne, funcType))));
                }
            }
            else
            {
                foreach (ReadOnlyMemory<byte> input in spec.Inputs)
                {
                    body.Add(Expression.Assign(parentVar, Expression.Call(readParent, Expression.Constant(input), consumed)));
                    body.Add(Expression.AddAssign(sum, BuildSwitchExpr(prop.PropertyType, Expression.Property(parentVar, prop))));
                }
            }
        }
        body.Add(sum);
        return Expression.Lambda<Func<int>>(Expression.Block(locals, body)).Compile();
    }
}
