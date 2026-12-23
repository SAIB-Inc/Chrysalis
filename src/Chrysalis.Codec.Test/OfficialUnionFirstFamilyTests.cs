using System.Buffers;
using System.Globalization;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Chrysalis.Codec.Serialization;
using Chrysalis.Codec.Serialization.Attributes;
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
using Chrysalis.Codec.Types.Plutus.Address;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using CScript = Chrysalis.Codec.Types.Cardano.Core.Scripts.Script;
using Credential = Chrysalis.Codec.Types.Cardano.Core.Transaction.Credential;
using PlutusCredential = Chrysalis.Codec.Types.Plutus.Address.Credential;
using PlutusScript = Chrysalis.Codec.Types.Plutus.Address.Script;
using Target = Chrysalis.Codec.Types.Cardano.Core.Certificates.Target;

namespace Chrysalis.Codec.Test;

// Top-level synthetic unions for CborRecord class cases and a manual case reader that consumes nothing.
[CborSerializable, CborUnion]
public readonly partial union SyntheticClassCaseUnion(CborClassCase, OtherClassCase) : ICborType;

[CborSerializable, CborList, CborIndex(0)]
public partial record CborClassCase([CborOrder(0)] int Tag) : CborRecord;

[CborSerializable, CborMap]
public partial record OtherClassCase([CborProperty(0)] int Value) : CborRecord;

[CborSerializable, CborUnion]
public readonly partial union ZeroProgressManualUnion(ZeroProgressManualCase) : ICborType;

public readonly record struct ZeroProgressManualCase : ICborType
{
    public ReadOnlyMemory<byte> Raw => default;
    public ulong ConstrIndex => 0;
    public bool IsIndefinite => false;
    public static ZeroProgressManualCase Read(ReadOnlyMemory<byte> data, out int bytesConsumed)
    {
        _ = data;
        bytesConsumed = 0;
        return default;
    }
    public static void Write(IBufferWriter<byte> output, ZeroProgressManualCase value)
    {
        _ = output;
        _ = value;
    }
}

public class OfficialUnionFirstFamilyTests
{
    // Provenance for D17 independent oracles:
    // - Nonce & Target (MoveInstantaneousReward): derived from IntersectMBO/cardano-ledger
    //   (commits 95b369053fd32422695a81fb7d5289d6dd35eee2 & 1d78754a701073420ab1b36a315d487cbdba9153, Apache-2.0,
    //   TestData/X7Attribution/{LICENSE,NOTICE-cardano-ledger}):
    //   * eras/allegra/impl/cddl/data/allegra.cddl:262 (`nonce = [0 // 1, hash32]`),
    //     sha256 e71cbf08f4fe62bb654f8371f4934eba750c17546b7d44c0c4f38b470eaabcd6
    //   * eras/allegra/impl/cddl/data/allegra.cddl:223 (`move_instantaneous_reward = [0 / 1, {* stake_credential => delta_coin} / coin]`),
    //     sha256 e71cbf08f4fe62bb654f8371f4934eba750c17546b7d44c0c4f38b470eaabcd6
    // - Relay: Pallas daecef59a1979d89515524d9583cc28655af182c:test_data/alonzo2.block (`84001917704447F4A4CDF6`)
    //   and TestData/X8Sources/ledger/conway.cbor (sha256 af8e6ddbe10cf726dd56ffb41a92830bca723954c287413a4c1077774d5679b3).
    // - DRep: TestData/X7CliGoldens.json ("ledger-conway") and TestData/X8Sources/ledger/conway.cbor.
    // - ProtocolParamUpdate: TestData/X7CliGoldens.json ("ledger-conway"), TestData/X8Sources/ledger/conway.cbor,
    //   and TestData/X8Sources/ledger/babbage.cbor (sha256 df17f7472a16c1c03add8a396633499b34f4bb900da4eb4a42bb76de355801cc).

    private static readonly byte[] NonceWire = Convert.FromHexString("82015820" + new string('1', 64));
    private static readonly byte[] TargetWire = Convert.FromHexString("1A004C4B40");
    private static readonly byte[] RelayWire = Convert.FromHexString("8400190BB9447F000001F6");
    private static readonly byte[] DRepWire = Convert.FromHexString("8102");
    private static readonly byte[] PpuWire = Convert.FromHexString("A1181B01");
    private const string Hash28Hex = "0102030405060708090A0B0C0D0E0F101112131415161718191A1B1C";
    private static readonly byte[] CertificateWire = Convert.FromHexString("82008200581C" + Hash28Hex);
    private static readonly byte[] GovActionWire = [0x81, 6];
    private static readonly byte[] ScriptWire = [0x82, 3, 0x44, 1, 2, 3, 4];
    private static readonly byte[] NativeScriptWire = Convert.FromHexString("8200581C" + Hash28Hex);
    private static readonly byte[] MetadatumWire = [0xA1, 1, 0x61, 0x61];
    private static readonly byte[] MetadatumIntWire = [0x24];
    private static readonly byte[] AuxiliaryDataWire = [0xD9, 1, 3, 0xA1, 0, 0xA1, 1, 0x61, 0x61];
    private static readonly byte[] LovelaceWire = Convert.FromHexString("1A001E8480");
    private static readonly byte[] LovelaceWithMultiAssetWire = Convert.FromHexString("821A001E8480A1581C" + Hash28Hex + "A1416105");
    private static readonly byte[] DatumHashWire = Convert.FromHexString("82005820" + new string('1', 64));
    private static readonly byte[] InlineDatumWire = Convert.FromHexString("8201D81843D87980");
    private static readonly byte[] RedeemerListWire = Convert.FromHexString("8184000000821903E81907D0");
    private static readonly byte[] RedeemerMapWire = Convert.FromHexString("A18200008200821903E81907D0");

    [Fact]
    public void FirstFamilyUnionsHoldOneReference()
    {
        Assert.Equal(IntPtr.Size, Unsafe.SizeOf<Nonce>());
        Assert.Equal(IntPtr.Size, Unsafe.SizeOf<Target>());
        Assert.Equal(IntPtr.Size, Unsafe.SizeOf<Relay>());
        Assert.Equal(IntPtr.Size, Unsafe.SizeOf<DRep>());
        Assert.Equal(IntPtr.Size, Unsafe.SizeOf<ProtocolParamUpdate>());
        Assert.Equal(IntPtr.Size, Unsafe.SizeOf<Certificate>());
        Assert.Equal(IntPtr.Size, Unsafe.SizeOf<GovAction>());
        Assert.Equal(IntPtr.Size, Unsafe.SizeOf<CScript>());
        Assert.Equal(IntPtr.Size, Unsafe.SizeOf<NativeScript>());
        Assert.Equal(IntPtr.Size, Unsafe.SizeOf<TransactionMetadatum>());
        Assert.Equal(IntPtr.Size, Unsafe.SizeOf<MetadatumInt>());
        Assert.Equal(IntPtr.Size, Unsafe.SizeOf<AuxiliaryData>());
        Assert.Equal(IntPtr.Size, Unsafe.SizeOf<OutputValue>());
        Assert.Equal(IntPtr.Size, Unsafe.SizeOf<MultiAsset>());
        Assert.Equal(IntPtr.Size, Unsafe.SizeOf<TokenBundle>());
        Assert.Equal(IntPtr.Size, Unsafe.SizeOf<DatumOption>());
        Assert.Equal(IntPtr.Size, Unsafe.SizeOf<Redeemers>());
        Assert.Equal(IntPtr.Size, Unsafe.SizeOf<PlutusData>());
        Assert.Equal(IntPtr.Size, Unsafe.SizeOf<PlutusBigInt>());
        Assert.Equal(IntPtr.Size, Unsafe.SizeOf<PlutusBool>());
        Assert.Equal(IntPtr.Size, Unsafe.SizeOf<CborPrimitive>());
        Assert.Equal(Unsafe.SizeOf<ReadOnlyMemory<byte>>() + IntPtr.Size, Unsafe.SizeOf<Block>()); // a lazy union: the bytes and a case number, no reference to a box
        Assert.Equal(IntPtr.Size, Unsafe.SizeOf<BlockHeaderBody>());
        Assert.Equal(Unsafe.SizeOf<ReadOnlyMemory<byte>>() + IntPtr.Size, Unsafe.SizeOf<Transaction>()); // as Block
        Assert.Equal(Unsafe.SizeOf<ReadOnlyMemory<byte>>() + IntPtr.Size, Unsafe.SizeOf<TransactionBody>()); // as Block
        Assert.Equal(IntPtr.Size, Unsafe.SizeOf<TransactionOutput>());
        Assert.Equal(IntPtr.Size, Unsafe.SizeOf<TransactionWitnessSet>());
        Assert.Equal(IntPtr.Size, Unsafe.SizeOf<PlutusCredential>());
        Assert.Equal(IntPtr.Size, Unsafe.SizeOf<Referenced<PlutusCredential>>());
        Assert.Equal(IntPtr.Size, Unsafe.SizeOf<CborOption<Referenced<PlutusCredential>>>());
    }

    [Fact]
    public void ReadUnionHoldsItsCaseAndReadingValueDoesNotDecodeAgain()
    {
        Nonce nonce = Nonce.Read(NonceWire);
        Target target = Target.Read(TargetWire);
        Relay relay = Relay.Read(RelayWire);
        DRep drep = DRep.Read(DRepWire);
        ProtocolParamUpdate ppu = ProtocolParamUpdate.Read(PpuWire);

        Assert.True(nonce.Value is NonceWithHash);
        Assert.True(target.Value is OtherAccountingPot);
        Assert.True(relay.Value is SingleHostAddr);
        Assert.True(drep.Value is Abstain);
        Assert.True(ppu.Value is ConwayProtocolParamUpdate);
        Assert.Same(nonce.Value, nonce.Value);
        Assert.Same(target.Value, target.Value);
        Assert.Same(relay.Value, relay.Value);
        Assert.Same(drep.Value, drep.Value);
        Assert.Same(ppu.Value, ppu.Value);
    }

    [Fact]
    public void SecondFamilyReadsAsItsCaseAndSerializesItsBytes()
    {
        Assert.True(Certificate.Read(CertificateWire) is StakeRegistration);
        Assert.True(CborSerializer.Deserialize<Certificate>(CertificateWire) is StakeRegistration);
        Assert.Equal(CertificateWire, CborSerializer.Serialize(Certificate.Read(CertificateWire)));
        Assert.True(GovAction.Read(GovActionWire) is InfoAction);
        Assert.True(CborSerializer.Deserialize<GovAction>(GovActionWire) is InfoAction);
        Assert.Equal(GovActionWire, CborSerializer.Serialize(GovAction.Read(GovActionWire)));
        Assert.True(CScript.Read(ScriptWire) is PlutusV3Script);
        Assert.True(CborSerializer.Deserialize<CScript>(ScriptWire) is PlutusV3Script);
        Assert.Equal(ScriptWire, CborSerializer.Serialize(CScript.Read(ScriptWire)));
        Assert.True(NativeScript.Read(NativeScriptWire) is ScriptPubKey);
        Assert.True(CborSerializer.Deserialize<NativeScript>(NativeScriptWire) is ScriptPubKey);
        Assert.Equal(NativeScriptWire, CborSerializer.Serialize(NativeScript.Read(NativeScriptWire)));
        Assert.True(TransactionMetadatum.Read(MetadatumWire) is MetadatumMap);
        Assert.True(CborSerializer.Deserialize<TransactionMetadatum>(MetadatumWire) is MetadatumMap);
        Assert.Equal(MetadatumWire, CborSerializer.Serialize(TransactionMetadatum.Read(MetadatumWire)));
        Assert.True(MetadatumInt.Read(MetadatumIntWire) is MetadatumIntLong);
        Assert.True(CborSerializer.Deserialize<MetadatumInt>(MetadatumIntWire) is MetadatumIntLong);
        Assert.Equal(MetadatumIntWire, CborSerializer.Serialize(MetadatumInt.Read(MetadatumIntWire)));
        (string Hex, Int128 Wide)[] wideIntegers =
        [
            ("3BFFFFFFFFFFFFFFFF", -(Int128)ulong.MaxValue - 1), ("3B8000000000000000", (Int128)long.MinValue - 1),
            ("3B7FFFFFFFFFFFFFFF", long.MinValue), ("20", -1)
        ];
        foreach ((string hex, Int128 wide) in wideIntegers)
        {
            byte[] bytes = Convert.FromHexString(hex);
            MetadatumIntLong integer = Assert.IsType<MetadatumIntLong>(TransactionMetadatum.Read(bytes).Value);
            Assert.Equal(wide, integer.WideValue);
            Assert.Equal(bytes, CborSerializer.Serialize(TransactionMetadatum.Read(bytes)));
        }
        MetadatumIntLong fitting = Assert.IsType<MetadatumIntLong>(TransactionMetadatum.Read(Convert.FromHexString("3B7FFFFFFFFFFFFFFF")).Value);
        Assert.Equal(long.MinValue, fitting.Value);
        Assert.True(AuxiliaryData.Read(AuxiliaryDataWire) is PostAlonzoAuxiliaryDataMap);
        Assert.True(CborSerializer.Deserialize<AuxiliaryData>(AuxiliaryDataWire) is PostAlonzoAuxiliaryDataMap);
        Assert.Equal(AuxiliaryDataWire, CborSerializer.Serialize(AuxiliaryData.Read(AuxiliaryDataWire)));
    }

    [Fact]
    public void ThirdFamilyReadsAsItsCaseAndSerializesItsBytes()
    {
        Assert.True(OutputValue.Read(LovelaceWire) is Lovelace);
        Assert.True(CborSerializer.Deserialize<OutputValue>(LovelaceWire) is Lovelace);
        Assert.Equal(LovelaceWire, CborSerializer.Serialize(OutputValue.Read(LovelaceWire)));
        Assert.True(OutputValue.Read(LovelaceWithMultiAssetWire) is LovelaceWithMultiAsset);
        Assert.True(CborSerializer.Deserialize<OutputValue>(LovelaceWithMultiAssetWire) is LovelaceWithMultiAsset);
        Assert.Equal(LovelaceWithMultiAssetWire, CborSerializer.Serialize(OutputValue.Read(LovelaceWithMultiAssetWire)));
        Assert.True(DatumOption.Read(DatumHashWire) is DatumHashOption);
        Assert.True(CborSerializer.Deserialize<DatumOption>(DatumHashWire) is DatumHashOption);
        Assert.Equal(DatumHashWire, CborSerializer.Serialize(DatumOption.Read(DatumHashWire)));
        Assert.True(DatumOption.Read(InlineDatumWire) is InlineDatumOption);
        Assert.True(CborSerializer.Deserialize<DatumOption>(InlineDatumWire) is InlineDatumOption);
        Assert.Equal(InlineDatumWire, CborSerializer.Serialize(DatumOption.Read(InlineDatumWire)));
        Assert.True(Redeemers.Read(RedeemerListWire) is RedeemerList);
        Assert.True(CborSerializer.Deserialize<Redeemers>(RedeemerListWire) is RedeemerList);
        Assert.Equal(RedeemerListWire, CborSerializer.Serialize(Redeemers.Read(RedeemerListWire)));
        Assert.True(Redeemers.Read(RedeemerMapWire) is RedeemerMap);
        Assert.True(CborSerializer.Deserialize<Redeemers>(RedeemerMapWire) is RedeemerMap);
        Assert.Equal(RedeemerMapWire, CborSerializer.Serialize(Redeemers.Read(RedeemerMapWire)));
        _ = Assert.Throws<CborDecodeException>(() => MultiAsset.Read(LovelaceWithMultiAssetWire.AsMemory(6)));
        _ = Assert.Throws<CborDecodeException>(() => TokenBundle.Read(new byte[] { 0xA1, 0x41, 0x61, 5 }));
    }

    [Fact]
    public void DefaultUnionValuesAreInspectableAndNonSerializable()
    {
        CheckDefault<Nonce>("Nonce(default)", static u => u is null, static (w, u) => Nonce.Write(w, u));
        CheckDefault<Target>("Target(default)", static u => u is null, static (w, u) => Target.Write(w, u));
        CheckDefault<Relay>("Relay(default)", static u => u is null, static (w, u) => Relay.Write(w, u));
        CheckDefault<DRep>("DRep(default)", static u => u is null, static (w, u) => DRep.Write(w, u));
        CheckDefault<ProtocolParamUpdate>("ProtocolParamUpdate(default)", static u => u is null, static (w, u) => ProtocolParamUpdate.Write(w, u));
        CheckDefault<Certificate>("Certificate(default)", static u => u is null, static (w, u) => Certificate.Write(w, u));
        CheckDefault<GovAction>("GovAction(default)", static u => u is null, static (w, u) => GovAction.Write(w, u));
        CheckDefault<CScript>("Script(default)", static u => u is null, static (w, u) => CScript.Write(w, u));
        CheckDefault<NativeScript>("NativeScript(default)", static u => u is null, static (w, u) => NativeScript.Write(w, u));
        CheckDefault<TransactionMetadatum>("TransactionMetadatum(default)", static u => u is null, static (w, u) => TransactionMetadatum.Write(w, u));
        CheckDefault<MetadatumInt>("MetadatumInt(default)", static u => u is null, static (w, u) => MetadatumInt.Write(w, u));
        CheckDefault<AuxiliaryData>("AuxiliaryData(default)", static u => u is null, static (w, u) => AuxiliaryData.Write(w, u));
        CheckDefault<OutputValue>("OutputValue(default)", static u => u is null, static (w, u) => OutputValue.Write(w, u));
        CheckDefault<MultiAsset>("MultiAsset(default)", static u => u is null, static (w, u) => MultiAsset.Write(w, u));
        CheckDefault<TokenBundle>("TokenBundle(default)", static u => u is null, static (w, u) => TokenBundle.Write(w, u));
        CheckDefault<DatumOption>("DatumOption(default)", static u => u is null, static (w, u) => DatumOption.Write(w, u));
        CheckDefault<Redeemers>("Redeemers(default)", static u => u is null, static (w, u) => Redeemers.Write(w, u));
        CheckDefault<PlutusData>("PlutusData(default)", static u => u is null, PlutusData.Write);
        CheckDefault<PlutusBigInt>("PlutusBigInt(default)", static u => u is null, PlutusBigInt.Write);
        CheckDefault<PlutusBool>("PlutusBool(default)", static u => u is null, PlutusBool.Write);
        CheckDefault<CborPrimitive>("CborPrimitive(default)", static u => u is null, CborPrimitive.Write);
        CheckDefault<Block>("Block(default)", static u => u is null, Block.Write);
        CheckDefault<BlockHeaderBody>("BlockHeaderBody(default)", static u => u is null, BlockHeaderBody.Write);
        CheckDefault<Transaction>("Transaction(default)", static u => u is null, Transaction.Write);
        CheckDefault<TransactionBody>("TransactionBody(default)", static u => u is null, TransactionBody.Write);
        CheckDefault<TransactionOutput>("TransactionOutput(default)", static u => u is null, TransactionOutput.Write);
        CheckDefault<TransactionWitnessSet>("TransactionWitnessSet(default)", static u => u is null, TransactionWitnessSet.Write);
        CheckDefault<PlutusCredential>("Credential(default)", static u => u is null, PlutusCredential.Write);
        CheckDefault<Referenced<PlutusCredential>>("Referenced(default)", static u => u is null, Referenced<PlutusCredential>.Write);
        CheckDefault<CborOption<Referenced<PlutusCredential>>>("CborOption(default)", static u => u is null, CborOption<Referenced<PlutusCredential>>.Write);
    }

    private static void CheckDefault<T>(string expectedToString, Func<T, bool> isNullPattern, Action<IBufferWriter<byte>, T> write)
        where T : struct, ICborType, IUnion, IEquatable<T>
    {
        T def = default;
        Assert.Null(def.Value);
        Assert.True(def.Raw.IsEmpty);
        Assert.True(def.Equals(default));
        Assert.Equal(expectedToString, def.ToString());
        Assert.True(isNullPattern(def));
        Assert.Equal(0UL, def.ConstrIndex);
        Assert.False(def.IsIndefinite);

        ArrayBufferWriter<byte> writer = new();
        _ = Assert.Throws<CborValidationException>(() => write(writer, def));
        _ = Assert.Throws<CborValidationException>(() => CborSerializer.Serialize(def));
        _ = Assert.Throws<CborValidationException>(() => CborSerializer.SerializeToMemory(def));
        _ = Assert.Throws<CborValidationException>(() => CborSerializer.GetEncodedLength(def));
    }

    // A union's constructor checks nothing, and a union holding stored bytes serializes through its Raw, so the union's own Write checks are observed on Write itself.
    private static void AssertWriteRefused(Action<IBufferWriter<byte>> write) =>
        _ = Assert.Throws<CborValidationException>(() => write(new ArrayBufferWriter<byte>()));

    [Fact]
    public void UnionConstructorsCheckNothingAndWriteRefusesWhatCannotBeWritten()
    {
        // The implicit union conversion and the nullable union conversion work cleanly.
        Abstain preparedAbstain = Abstain.Create(2);
        DRep implicitConverted = preparedAbstain;
        Assert.True(implicitConverted is Abstain);
        DRep? nullableDRep = preparedAbstain;
        Assert.True(nullableDRep.HasValue && nullableDRep.Value is Abstain);

        // Indefinite-array case accepted by public constructor.
        DRep indefDRep = new(Abstain.Read(Convert.FromHexString("9F02FF")));
        Assert.True(indefDRep is Abstain);

        // Uninitialized required-field structs build and Write refuses them with CborValidationException, with one error for a union that holds no case and one whose case holds no bytes; a wrong tag is refused by Create.
        CborValidationException noCase = Assert.Throws<CborValidationException>(() => DRep.Write(new ArrayBufferWriter<byte>(), default));
        CborValidationException noBytes = Assert.Throws<CborValidationException>(() => DRep.Write(new ArrayBufferWriter<byte>(), new DRep(default(Abstain))));
        Assert.Equal((noCase.Expected, noCase.Actual), (noBytes.Expected, noBytes.Actual));
        AssertWriteRefused(w => Nonce.Write(w, new Nonce(default(NonceWithoutHash))));
        AssertWriteRefused(w => Relay.Write(w, new Relay(default(SingleHostAddr))));
        AssertWriteRefused(w => Target.Write(w, new Target(default(OtherAccountingPot))));
        AssertWriteRefused(w => DRep.Write(w, new DRep(Abstain.Create(3))));
        AssertWriteRefused(w => Nonce.Write(w, new Nonce(NonceWithoutHash.Create(9))));
        AssertWriteRefused(w => Relay.Write(w, new Relay(MultiHostName.Create(0, "a.invalid"))));

        // Truncated optional-before-required [1, null] SingleHostName: Write refuses it (minItems = 3).
        object truncatedHost = default(SingleHostName);
        typeof(SingleHostName).GetProperty("_raw", BindingFlags.Instance | BindingFlags.NonPublic)!
            .SetValue(truncatedHost, new ReadOnlyMemory<byte>(Convert.FromHexString("8201F6")));
        AssertWriteRefused(w => Relay.Write(w, new Relay((SingleHostName)truncatedHost)));

        // Synthetic CborRecord class case: null! holds nothing; a tampered or stale Raw is refused by Write.
        SyntheticClassCaseUnion nullWrapped = new((CborClassCase)null!);
        Assert.Null(nullWrapped.Value);

        CborClassCase validClassCase = CborClassCase.Create(0);
        Assert.True(new SyntheticClassCaseUnion(validClassCase) is CborClassCase);
        AssertWriteRefused(w => SyntheticClassCaseUnion.Write(w, new SyntheticClassCaseUnion(validClassCase with { Raw = Convert.FromHexString("8109") })));
        AssertWriteRefused(w => SyntheticClassCaseUnion.Write(w, new SyntheticClassCaseUnion(validClassCase with { Raw = Convert.FromHexString("816178") })));
        AssertWriteRefused(w => SyntheticClassCaseUnion.Write(w, new SyntheticClassCaseUnion(validClassCase with { Raw = Convert.FromHexString("81") })));

        // The case's own reader refuses bad map content.
        _ = Assert.Throws<CborDecodeException>(() => SyntheticClassCaseUnion.Read(Convert.FromHexString("A1006178")));
        _ = Assert.Throws<CborDecodeException>(() => SyntheticClassCaseUnion.Read(Convert.FromHexString("A200010002")));
        _ = Assert.Throws<CborDecodeException>(() => SyntheticClassCaseUnion.Read(Convert.FromHexString("A1616101")));

        byte[] validMapRaw = Convert.FromHexString("A10007");
        SyntheticClassCaseUnion validMapUnion = new(OtherClassCase.Read(validMapRaw));
        Assert.Equal(validMapRaw, CborSerializer.Serialize(validMapUnion));
        Assert.True(SyntheticClassCaseUnion.Read(validMapRaw) is OtherClassCase { Value: 7 });

        // Common-only maps keep their CLR variant in the constructor, while Read deterministically chooses Conway.
        byte[] emptyMap = Convert.FromHexString("A0");
        byte[] commonKeyZero = Convert.FromHexString("A100182C");
        ProtocolParamUpdate bEmpty = new(BabbageProtocolParamUpdate.Read(emptyMap));
        ProtocolParamUpdate cEmpty = new(ConwayProtocolParamUpdate.Read(emptyMap));
        ProtocolParamUpdate bCommon = new(BabbageProtocolParamUpdate.Read(commonKeyZero));
        ProtocolParamUpdate cCommon = new(ConwayProtocolParamUpdate.Read(commonKeyZero));
        Assert.True(bEmpty is BabbageProtocolParamUpdate);
        Assert.True(cEmpty is ConwayProtocolParamUpdate);
        Assert.True(bCommon is BabbageProtocolParamUpdate);
        Assert.True(cCommon is ConwayProtocolParamUpdate);
        Assert.False(bEmpty.Equals(cEmpty));
        Assert.True(ProtocolParamUpdate.Read(emptyMap) is ConwayProtocolParamUpdate);
        Assert.True(ProtocolParamUpdate.Read(commonKeyZero) is ConwayProtocolParamUpdate);

        // A case with no stored bytes has an empty Raw and still writes: its own writer encodes it fresh.
        ProtocolParamUpdate freshDefaultConway = new(default(ConwayProtocolParamUpdate));
        Assert.True(freshDefaultConway.Raw.IsEmpty);
        Assert.Equal(emptyMap, CborSerializer.Serialize(freshDefaultConway));
        Assert.True(ProtocolParamUpdate.Read(CborSerializer.Serialize(freshDefaultConway)) is ConwayProtocolParamUpdate);

        // Babbage-only keys 12..15 round-trip as BabbageProtocolParamUpdate.
        foreach (string hex in new[] { "A10C00", "A10D00", "A10E820900", "A10F00" })
        {
            byte[] raw = Convert.FromHexString(hex);
            ProtocolParamUpdate ppu = ProtocolParamUpdate.Read(raw);
            Assert.True(ppu is BabbageProtocolParamUpdate);
            Assert.Equal(raw, CborSerializer.Serialize(ppu));
        }

        // Key 14 is the [major, minor] protocol_version pair of every era: the update reads both parts and Create writes the pair.
        byte[] versionWire = Convert.FromHexString("A10E820900");
        BabbageProtocolParamUpdate versionUpdate = BabbageProtocolParamUpdate.Read(versionWire);
        Assert.Equal(9UL, versionUpdate.ProtocolVersion?.Major);
        Assert.Equal(0UL, versionUpdate.ProtocolVersion?.SequenceNumber);
        Assert.Equal(versionWire, BabbageProtocolParamUpdate.Create(protocolVersion: ProtocolVersion.Create(9, 0)).Raw.ToArray());
    }

    // Dispatch adds no check of its own: the union reads as the case's own reader reads (both throw, the union a CborDecodeException, or the union holds the same case type with the same Raw).
    internal static void AssertReadsAsCase(Func<byte[], object> readUnion, Func<byte[], object> readCase, string hex)
    {
        byte[] bytes = Convert.FromHexString(hex);
        object expected;
        try { expected = readCase(bytes); }
        catch (Exception error) when (CborError.IsDecodeFailure(error))
        {
            _ = Assert.Throws<CborDecodeException>(() => readUnion(bytes));
            return;
        }
        object actual = ((IUnion)readUnion(bytes)).Value!;
        Assert.Equal(expected.GetType(), actual.GetType());
        Assert.Equal(((ICborType)expected).Raw.ToArray(), ((ICborType)actual).Raw.ToArray());
    }

    // Reads through a type's Read(ReadOnlyMemory<byte>) by reflection; the reader's own exception comes out unwrapped.
    internal static Func<byte[], object> Reader(Type type)
    {
        MethodInfo read = type.GetMethod("Read", [typeof(ReadOnlyMemory<byte>)])!;
        return wire => read.Invoke(null, BindingFlags.DoNotWrapExceptions, null, [new ReadOnlyMemory<byte>(wire)], null)!;
    }

    [Fact]
    public void DirectReadIngressRejectsMalformedRootsCountsAndMapsAndReadsTheRestAsTheCase()
    {
        // Empty input and rejected roots across all 5 unions.
        foreach (string hex in new[] { "", "80", "F6", "F7", "FF" })
        {
            byte[] bytes = Convert.FromHexString(hex);
            _ = Assert.Throws<CborDecodeException>(() => Nonce.Read(bytes));
            _ = Assert.Throws<CborDecodeException>(() => Target.Read(bytes));
            _ = Assert.Throws<CborDecodeException>(() => Relay.Read(bytes));
            _ = Assert.Throws<CborDecodeException>(() => DRep.Read(bytes));
            _ = Assert.Throws<CborDecodeException>(() => ProtocolParamUpdate.Read(bytes));
        }

        // None of the first five unions has a tagged case.
        _ = Assert.Throws<CborDecodeException>(() => Nonce.Read((byte[])[0xC1, .. NonceWire]));
        _ = Assert.Throws<CborDecodeException>(() => Target.Read((byte[])[0xC1, .. TargetWire]));
        _ = Assert.Throws<CborDecodeException>(() => Relay.Read((byte[])[0xC1, .. RelayWire]));
        _ = Assert.Throws<CborDecodeException>(() => DRep.Read((byte[])[0xC1, .. DRepWire]));
        _ = Assert.Throws<CborDecodeException>(() => ProtocolParamUpdate.Read((byte[])[0xC1, .. PpuWire]));

        // Truncated and wrong-shape payloads on direct Nonce.Read; the item count the dispatch holds is checked.
        foreach (string hex in new[] { "81", "8201582001", "81FF", "8101", "820005" })
        {
            _ = Assert.Throws<CborDecodeException>(() => Nonce.Read(Convert.FromHexString(hex)));
        }
        _ = Assert.Throws<CborDecodeException>(() => Relay.Read(Convert.FromHexString("8201F6")));

        // Open-ended lists with no end marker or extra items read as the case's own reader reads them.
        AssertReadsAsCase(static b => Nonce.Read(b), static b => NonceWithoutHash.Read(b), "9F00");
        AssertReadsAsCase(static b => Nonce.Read(b), static b => NonceWithHash.Read(b), "9F01FF");
        AssertReadsAsCase(static b => DRep.Read(b), static b => DRepAddrKeyHash.Read(b), "9F00FF");
        AssertReadsAsCase(static b => Relay.Read(b), static b => SingleHostName.Read(b), "9F01F6FF");
        _ = Assert.Throws<CborDecodeException>(() => SingleHostName.Read(Convert.FromHexString("9F01F6FF")));
        Assert.Equal(3, Assert.Throws<SAIB.Cbor.CborException>(() => HardForkInitiationAction.Read(Convert.FromHexString("9F01F6FFFF"), out _)).Offset);

        // ProtocolParamUpdate hostile map inputs (missing 0xFF break and stray 0xFF values).
        foreach (string hex in new[] { "BF0001", "A100FF", "BF00FFFF", "A1FF" })
        {
            _ = Assert.Throws<CborDecodeException>(() => ProtocolParamUpdate.Read(Convert.FromHexString(hex)));
        }

        // Streaming trailing-item preservation across all 5 unions.
        byte[] twoNonces = Convert.FromHexString("81008100");
        _ = Nonce.Read(twoNonces, out int nConsumed);
        Assert.Equal(2, nConsumed);

        byte[] twoTargets = Convert.FromHexString("0506");
        _ = Target.Read(twoTargets, out int tConsumed);
        Assert.Equal(1, tConsumed);

        byte[] twoRelays = Convert.FromHexString("8202616182026162");
        _ = Relay.Read(twoRelays, out int rConsumed);
        Assert.Equal(4, rConsumed);

        byte[] twoDReps = Convert.FromHexString("81028103");
        _ = DRep.Read(twoDReps, out int dConsumed);
        Assert.Equal(2, dConsumed);

        byte[] twoUpdates = Convert.FromHexString("A10001A10002");
        _ = ProtocolParamUpdate.Read(twoUpdates, out int pConsumed);
        Assert.Equal(3, pConsumed);

        // An external manual reader that consumes nothing is the case's own business: the union returns what it returned.
        AssertReadsAsCase(static b => ZeroProgressManualUnion.Read(b), static b => ZeroProgressManualCase.Read(b, out _), "01");

        // 0xF6 and 0xF7 permitted as nullable fields inside SingleHostAddr.
        foreach (string hex in new[] { "8400F6F6F6", "8400F7F7F7" })
        {
            Relay relay = Relay.Read(Convert.FromHexString(hex));
            SingleHostAddr addr = Assert.IsType<SingleHostAddr>(relay.Value);
            Assert.Null(addr.Port);
            Assert.Null(addr.Ipv4);
            Assert.Null(addr.Ipv6);
        }
    }

    [Fact]
    public void SecondFamilyRejectsWhatItCannotRead()
    {
        _ = Assert.Throws<CborDecodeException>(() => Certificate.Read((byte[])[0xC1, .. CertificateWire]));
        _ = Assert.Throws<CborDecodeException>(() => GovAction.Read((byte[])[0xC1, .. GovActionWire]));
        _ = Assert.Throws<CborDecodeException>(() => CScript.Read((byte[])[0xC1, .. ScriptWire]));
        _ = Assert.Throws<CborDecodeException>(() => NativeScript.Read((byte[])[0xC1, .. NativeScriptWire]));
        _ = Assert.Throws<CborDecodeException>(() => TransactionMetadatum.Read((byte[])[0xC1, .. MetadatumWire]));
        _ = Assert.Throws<CborDecodeException>(() => MetadatumInt.Read((byte[])[0xC1, .. MetadatumIntWire]));
        _ = Assert.Throws<CborDecodeException>(() => Certificate.Read(new byte[] { 0x81, 0 }));
        _ = Assert.Throws<CborDecodeException>(() => GovAction.Read(new byte[] { 0x82, 6, 0 }));

        AssertWriteRefused(w => Certificate.Write(w, new Certificate(default(StakeRegistration))));
        Credential credential = Credential.Create(0, new Hash28(new byte[28]));
        AssertWriteRefused(w => Certificate.Write(w, StakeRegistration.Create(1, credential)));
        byte[] positive = CborSerializer.Serialize<TransactionMetadatum>(MetadatumIntLong.Create(5));
        Assert.True(TransactionMetadatum.Read(positive) is MetadatumIntUlong { Value: 5 });
    }

    [Fact]
    public void SecondFamilyReadAndConstructAllocateOneCaseBoxAndSwitchAllocatesZeroBytes()
    {
        int sink = 0;
        object? boxed = null;

        StakeRegistration certificateCase = StakeRegistration.Read(CertificateWire);
        Certificate certificate = certificateCase;
        AssertOneCaseBox(() => sink = Certificate.Read(CertificateWire).Raw.Length, () => boxed = StakeRegistration.Read(CertificateWire));
        AssertOneCaseBox(() => { Certificate x = certificateCase; sink = x.Raw.Length; }, () => boxed = certificateCase);
        Assert.Equal(0, Bytes(() => sink = certificate is StakeRegistration ? 1 : 0));

        InfoAction govActionCase = InfoAction.Read(GovActionWire);
        GovAction govAction = govActionCase;
        AssertOneCaseBox(() => sink = GovAction.Read(GovActionWire).Raw.Length, () => boxed = InfoAction.Read(GovActionWire));
        AssertOneCaseBox(() => { GovAction x = govActionCase; sink = x.Raw.Length; }, () => boxed = govActionCase);
        Assert.Equal(0, Bytes(() => sink = govAction is InfoAction ? 1 : 0));

        PlutusV3Script scriptCase = PlutusV3Script.Read(ScriptWire);
        CScript script = scriptCase;
        AssertOneCaseBox(() => sink = CScript.Read(ScriptWire).Raw.Length, () => boxed = PlutusV3Script.Read(ScriptWire));
        AssertOneCaseBox(() => { CScript x = scriptCase; sink = x.Raw.Length; }, () => boxed = scriptCase);
        Assert.Equal(0, Bytes(() => sink = script is PlutusV3Script ? 1 : 0));

        ScriptPubKey nativeScriptCase = ScriptPubKey.Read(NativeScriptWire);
        NativeScript nativeScript = nativeScriptCase;
        AssertOneCaseBox(() => sink = NativeScript.Read(NativeScriptWire).Raw.Length, () => boxed = ScriptPubKey.Read(NativeScriptWire));
        AssertOneCaseBox(() => { NativeScript x = nativeScriptCase; sink = x.Raw.Length; }, () => boxed = nativeScriptCase);
        Assert.Equal(0, Bytes(() => sink = nativeScript is ScriptPubKey ? 1 : 0));

        MetadatumMap metadatumCase = MetadatumMap.Read(MetadatumWire);
        TransactionMetadatum metadatum = metadatumCase;
        AssertOneCaseBox(() => sink = TransactionMetadatum.Read(MetadatumWire).Raw.Length, () => boxed = MetadatumMap.Read(MetadatumWire));
        AssertOneCaseBox(() => { TransactionMetadatum x = metadatumCase; sink = x.Raw.Length; }, () => boxed = metadatumCase);
        Assert.Equal(0, Bytes(() => sink = metadatum is MetadatumMap ? 1 : 0));

        MetadatumIntLong metadatumIntCase = MetadatumIntLong.Read(MetadatumIntWire);
        MetadatumInt metadatumInt = metadatumIntCase;
        AssertOneCaseBox(() => sink = MetadatumInt.Read(MetadatumIntWire).Raw.Length, () => boxed = MetadatumIntLong.Read(MetadatumIntWire));
        AssertOneCaseBox(() => { MetadatumInt x = metadatumIntCase; sink = x.Raw.Length; }, () => boxed = metadatumIntCase);
        Assert.Equal(0, Bytes(() => sink = metadatumInt is MetadatumIntLong ? 1 : 0));

        PostAlonzoAuxiliaryDataMap auxiliaryDataCase = PostAlonzoAuxiliaryDataMap.Read(AuxiliaryDataWire);
        AuxiliaryData auxiliaryData = auxiliaryDataCase;
        AssertOneCaseBox(() => sink = AuxiliaryData.Read(AuxiliaryDataWire).Raw.Length, () => boxed = PostAlonzoAuxiliaryDataMap.Read(AuxiliaryDataWire));
        AssertOneCaseBox(() => { AuxiliaryData x = auxiliaryDataCase; sink = x.Raw.Length; }, () => boxed = auxiliaryDataCase);
        Assert.Equal(0, Bytes(() => sink = auxiliaryData is PostAlonzoAuxiliaryDataMap ? 1 : 0));
        GC.KeepAlive(sink);
        GC.KeepAlive(boxed);
    }

    // The case box of the Conway auxiliary data map has the size it had before key 5 was read: the map has no generated member for key 5, and one more member is one more
    // 16-byte slice in every box (UnionBench.ConstructSecondFamily). The literal is what the parent of C6 measures for the union read, which the test above ties to the case read.
    [Fact]
    public void ConwayAuxiliaryDataMapBoxAllocatesItsBaseBytes()
    {
        int sink = 0;
        Assert.Equal(120L, Bytes(() => sink = AuxiliaryData.Read(AuxiliaryDataWire).Raw.Length));
        GC.KeepAlive(sink);
    }

    [Fact]
    public void ThirdFamilyRejectsWhatItCannotRead()
    {
        Assert.Multiple(
            () => Assert.Throws<CborDecodeException>(() => OutputValue.Read((byte[])[0xC1, .. LovelaceWire])),
            () => Assert.Throws<CborDecodeException>(() => DatumOption.Read((byte[])[0xC1, .. DatumHashWire])),
            () => Assert.Throws<CborDecodeException>(() => Redeemers.Read((byte[])[0xC1, .. RedeemerMapWire])));
        _ = Assert.Throws<CborDecodeException>(() => OutputValue.Read(new byte[] { 0x81, 0 }));
        _ = Assert.Throws<CborDecodeException>(() => OutputValue.Read(new byte[] { 0x83, 0, 0xA0, 0 }));
        _ = Assert.Throws<CborDecodeException>(() => DatumOption.Read(new byte[] { 0x82, 2, 0 }));
        _ = Assert.Throws<CborDecodeException>(() => DatumOption.Read((byte[])[0x83, .. DatumHashWire.AsSpan(1), 0]));
        _ = Assert.Throws<CborDecodeException>(() => Redeemers.Read(Convert.FromHexString("60")));
        AssertWriteRefused(w => DatumOption.Write(w, new DatumOption(default(InlineDatumOption))));
        AssertWriteRefused(w => DatumOption.Write(w, DatumHashOption.Create(1, new DatumHash(new byte[32]))));
    }

    [Fact]
    public void ThirdFamilyReadAndConstructAllocateOneCaseBoxAndSwitchAllocatesZeroBytes()
    {
        int sink = 0;
        object? boxed = null;

        LovelaceWithMultiAsset amountCase = LovelaceWithMultiAsset.Read(LovelaceWithMultiAssetWire);
        OutputValue amount = amountCase;
        AssertOneCaseBox(() => sink = OutputValue.Read(LovelaceWithMultiAssetWire).Raw.Length, () => boxed = LovelaceWithMultiAsset.Read(LovelaceWithMultiAssetWire));
        AssertOneCaseBox(() => { OutputValue x = amountCase; sink = x.Raw.Length; }, () => boxed = amountCase);
        Assert.Equal(0, Bytes(() => sink = amount is LovelaceWithMultiAsset ? 1 : 0));

        InlineDatumOption datumCase = InlineDatumOption.Read(InlineDatumWire);
        DatumOption datum = datumCase;
        AssertOneCaseBox(() => sink = DatumOption.Read(InlineDatumWire).Raw.Length, () => boxed = InlineDatumOption.Read(InlineDatumWire));
        AssertOneCaseBox(() => { DatumOption x = datumCase; sink = x.Raw.Length; }, () => boxed = datumCase);
        Assert.Equal(0, Bytes(() => sink = datum is InlineDatumOption ? 1 : 0));

        RedeemerMap redeemersCase = RedeemerMap.Read(RedeemerMapWire);
        Redeemers redeemers = redeemersCase;
        AssertOneCaseBox(() => sink = Redeemers.Read(RedeemerMapWire).Raw.Length, () => boxed = RedeemerMap.Read(RedeemerMapWire));
        AssertOneCaseBox(() => { Redeemers x = redeemersCase; sink = x.Raw.Length; }, () => boxed = redeemersCase);
        Assert.Equal(0, Bytes(() => sink = redeemers is RedeemerMap ? 1 : 0));

        MultiAssetOutput assets = amountCase.MultiAsset;
        AssertOneCaseBox(() => { MultiAsset x = assets; sink = x.Raw.Length; }, () => boxed = assets);
        TokenBundleOutput bundle = Assert.Single(assets.Value).Value;
        AssertOneCaseBox(() => { TokenBundle x = bundle; sink = x.Raw.Length; }, () => boxed = bundle);
        GC.KeepAlive(sink);
        GC.KeepAlive(boxed);
    }

    private const string PlutusCredentialWire = "D8799F581C" + Hash28Hex + "FF";
    private const string PointerWire = "D87A83010203";

    [Fact]
    public void FourthFamilyReadsAsItsCaseAndWritesItsBytes()
    {
        (string Hex, Type Case)[] integers =
        [
            ("1A001E8480", typeof(PlutusUint64)), ("3903E7", typeof(PlutusInt64)),
            ("C249010000000000000000", typeof(PlutusBigUint)), ("C349010000000000000000", typeof(PlutusBigNint))
        ];
        CheckVectors(PlutusData.Read, PlutusData.Write,
            [("D8799F0102FF", typeof(PlutusConstr)), ("A10102", typeof(PlutusMap)), ("9F0102FF", typeof(PlutusList)), .. integers, ("4401020304", typeof(PlutusBoundedBytes))]);
        CheckVectors(PlutusBigInt.Read, PlutusBigInt.Write, integers);
        CheckVectors(PlutusBool.Read, PlutusBool.Write, [("D87980", typeof(PlutusFalse)), ("D87A80", typeof(PlutusTrue))]);
        CheckVectors(CborPrimitive.Read, CborPrimitive.Write,
            [("182A", typeof(CborInt)), ("1A80000000", typeof(CborLong)), ("1BFFFFFFFFFFFFFFFF", typeof(CborULong)),
             ("6161", typeof(CborString)), ("4101", typeof(CborBytes)), ("F5", typeof(CborBool)), ("F6", typeof(CborNull)),
             ("FB3FF8000000000000", typeof(CborDouble)), ("8101", typeof(CborArray)), ("A10102", typeof(CborMap))]);
        Assert.Equal(new byte[] { 0xF6 }, CborSerializer.Serialize<CborPrimitive>(new CborNull()));
        CheckVectors(PlutusCredential.Read, PlutusCredential.Write, [(PlutusCredentialWire, typeof(VerificationKey)), ("D87A9F581C" + Hash28Hex + "FF", typeof(PlutusScript))]);
        CheckVectors(Referenced<PlutusCredential>.Read, Referenced<PlutusCredential>.Write,
            [("D87981" + PlutusCredentialWire, typeof(Inline<PlutusCredential>)), (PointerWire, typeof(PointerRef<PlutusCredential>))]);
        CheckVectors(CborOption<Referenced<PlutusCredential>>.Read, CborOption<Referenced<PlutusCredential>>.Write,
            [("D8799F" + PointerWire + "FF", typeof(Some<Referenced<PlutusCredential>>)), ("D87A80", typeof(None<Referenced<PlutusCredential>>))]);

        byte[] wideNegative = Convert.FromHexString("3B8000000000000000");
        Assert.All([PlutusData.Read(wideNegative).Value, PlutusBigInt.Read(wideNegative).Value], held =>
        {
            PlutusBigNint value = Assert.IsType<PlutusBigNint>(held);
            Assert.Equal(wideNegative, value.Raw.ToArray());
            Assert.Equal(wideNegative[1..], value.Value.ToArray());
        });
    }

    private static void CheckVectors<T>(Func<ReadOnlyMemory<byte>, T> read, Action<IBufferWriter<byte>, T> write, (string Hex, Type Case)[] vectors)
        where T : ICborType, IUnion
    {
        ArrayBufferWriter<byte> output = new();
        foreach ((string hex, Type expected) in vectors)
        {
            byte[] bytes = Convert.FromHexString(hex);
            T value = read(bytes);
            Assert.IsType(expected, value.Value);
            Assert.Equal(bytes, value.Raw.ToArray());
            write(output, value);
            Assert.Equal(bytes, output.WrittenSpan.ToArray());
            output.Clear();
        }
    }

    [Fact]
    public void FourthFamilyRejectsForeignWireAndDefaultWrites()
    {
        byte[] foreign = [0x41, 0];
        Assert.Equal(nameof(PlutusData), UnionPathComponent(Assert.Throws<CborDecodeException>(() => PlutusData.Read("`"u8.ToArray())).TypePath));
        Assert.Equal(nameof(PlutusBigInt), UnionPathComponent(Assert.Throws<CborDecodeException>(() => PlutusBigInt.Read(foreign)).TypePath));
        Assert.Equal(nameof(CborPrimitive), UnionPathComponent(Assert.Throws<CborDecodeException>(() => CborPrimitive.Read(new byte[] { 0xC0 })).TypePath));
        Assert.Equal(nameof(PlutusBool), UnionPathComponent(Assert.Throws<CborDecodeException>(() => PlutusBool.Read(foreign)).TypePath));
        Assert.Equal(nameof(Chrysalis.Codec.Types.Plutus.Address.Credential), UnionPathComponent(Assert.Throws<CborDecodeException>(() => PlutusCredential.Read(foreign)).TypePath));
        Assert.Equal(nameof(Referenced<>), UnionPathComponent(Assert.Throws<CborDecodeException>(() => Referenced<PlutusCredential>.Read(foreign)).TypePath));
        Assert.Equal(nameof(CborOption<>), UnionPathComponent(Assert.Throws<CborDecodeException>(() => CborOption<Referenced<PlutusCredential>>.Read(foreign)).TypePath));
        AssertWriteRefused(w => PlutusData.Write(w, default));
        AssertWriteRefused(w => PlutusBigInt.Write(w, default));
        AssertWriteRefused(w => PlutusBool.Write(w, default));
        AssertWriteRefused(w => CborPrimitive.Write(w, default));
        AssertWriteRefused(w => PlutusCredential.Write(w, default));
        AssertWriteRefused(w => Referenced<PlutusCredential>.Write(w, default));
        AssertWriteRefused(w => CborOption<Referenced<PlutusCredential>>.Write(w, default));
    }

    private static string UnionPathComponent(string path)
    {
        int generic = path.IndexOf('<', StringComparison.Ordinal);
        string outer = generic < 0 ? path : path[..generic];
        return outer[(outer.LastIndexOf('.', StringComparison.Ordinal) + 1)..];
    }

    [Fact]
    public void FourthFamilyReadAllocatesOneCaseBox()
    {
        int sink = 0;
        object? boxed = null;
        byte[] credential = Convert.FromHexString(PlutusCredentialWire);
        byte[] option = Convert.FromHexString("D8799F" + PointerWire + "FF");
        AssertOneCaseBox(() => sink = PlutusData.Read(LovelaceWire).Raw.Length, () => boxed = PlutusUint64.Read(LovelaceWire));
        AssertOneCaseBox(() => sink = PlutusCredential.Read(credential).Raw.Length, () => boxed = VerificationKey.Read(credential));
        AssertOneCaseBox(() => sink = CborOption<Referenced<PlutusCredential>>.Read(option).Raw.Length, () => boxed = Some<Referenced<PlutusCredential>>.Read(option));
        GC.KeepAlive(sink);
        GC.KeepAlive(boxed);
    }

    [Fact]
    public void FourthFamilyGenericCasesComposeAndRoundTrip()
    {
        Referenced<PlutusCredential> inline = Inline<PlutusCredential>.Create(VerificationKey.Create(new byte[28]));
        Referenced<PlutusCredential> pointer = PointerRef<PlutusCredential>.Create(1, 2, 3);
        CborOption<Referenced<PlutusCredential>> none = None<Referenced<PlutusCredential>>.Create();
        CborOption<Referenced<PlutusCredential>> some = Some<Referenced<PlutusCredential>>.Create(pointer);
        static int Position(Referenced<PlutusCredential> reference) => reference switch
        {
            Inline<PlutusCredential> => 0,
            PointerRef<PlutusCredential> p => (int)p.SlotNumber,
            null => -1
        };
        static int PositionOrNone(CborOption<Referenced<PlutusCredential>> option) => option switch
        {
            None<Referenced<PlutusCredential>> => -2,
            Some<Referenced<PlutusCredential>> s => Position(s.Value),
            null => -1
        };
        Assert.Equal(0, Position(inline));
        Assert.Equal(1, Position(pointer));
        Assert.Equal(-2, PositionOrNone(none));
        byte[] bytes = CborSerializer.Serialize(some);
        Assert.Equal(1, PositionOrNone(CborOption<Referenced<PlutusCredential>>.Read(bytes)));
    }

    [Fact]
    public void FourthFamilyWriteRejectsBytelessMembersButNotFieldlessCases()
    {
        PlutusData integer = new(default(PlutusUint64));
        Referenced<PlutusCredential> reference = new(default(Inline<PlutusCredential>));
        AssertWriteRefused(w => PlutusData.Write(w, integer));
        AssertWriteRefused(w => Referenced<PlutusCredential>.Write(w, reference));
        _ = Assert.Throws<CborValidationException>(() => RedeemerValue.Create(integer, ExUnits.Create(1, 2)));
        ArrayBufferWriter<byte> output = new();
        CborOption<PlutusData>.Write(output, new CborOption<PlutusData>(default(None<PlutusData>)));
        Assert.Equal(None<PlutusData>.Create().Raw.ToArray(), output.WrittenSpan.ToArray());
        output.Clear();
        PlutusData.Write(output, new PlutusData(default(PlutusFalse)));
        Assert.Equal(PlutusFalse.Create().Raw.ToArray(), output.WrittenSpan.ToArray());
    }

    [Fact]
    public void FifthFamilyReadsAllocateOneCaseBox()
    {
        byte[] list = Convert.FromHexString("82581D" + new string('0', 58) + "00");
        byte[] body = Convert.FromHexString("A3008001800200");
        byte[] header = Convert.FromHexString(X16UnionTests.BabbageHeaderWire);
        byte[] witnesses = [0xA1, 0x00, 0x80];
        object? boxed = null;
        int sink = 0;
        AssertOneCaseBox(() => sink = TransactionOutput.Read(list).Raw.Length, () => boxed = AlonzoTransactionOutput.Read(list));
        Assert.Equal(0L, Bytes(() => sink = TransactionBody.Read(body).Raw.Length)); // a lazy union reads no case, so there is no case box to count
        AssertOneCaseBox(() => sink = BlockHeaderBody.Read(header).Raw.Length, () => boxed = BabbageHeaderBody.Read(header));
        AssertOneCaseBox(() => sink = TransactionWitnessSet.Read(witnesses).Raw.Length, () => boxed = PostAlonzoTransactionWitnessSet.Read(witnesses));
        GC.KeepAlive(boxed);
        Assert.Equal(witnesses.Length, sink);
    }

    private static string CSharpTypeName(Type type) => type.IsGenericType
        ? type.GetGenericTypeDefinition().FullName!.Split('`')[0] + "<" + string.Join(", ", type.GetGenericArguments().Select(CSharpTypeName)) + ">"
        : type.FullName!;

    private static long Bytes(Action action) => AllocationAssert.Measure(action, action);

    internal static void AssertOneCaseBox(Action unionStep, Action boxedCaseStep)
    {
        long caseBox = Bytes(boxedCaseStep);
        Assert.True(caseBox > 0, "Boxing the case allocated nothing, so the measurement proves nothing.");
        Assert.Equal(caseBox, Bytes(unionStep));
    }

    [Fact]
    public void FirstFamilyReadAndConstructAllocateOneCaseBoxAndSwitchAndValueAllocateZeroBytes()
    {
        NonceWithHash nonceCase = NonceWithHash.Read(NonceWire);
        OtherAccountingPot targetCase = OtherAccountingPot.Read(TargetWire);
        SingleHostAddr relayCase = SingleHostAddr.Read(RelayWire);
        Abstain drepCase = Abstain.Read(DRepWire);
        ConwayProtocolParamUpdate ppuCase = ConwayProtocolParamUpdate.Read(PpuWire);

        Nonce nonceVal = nonceCase;
        Target targetVal = targetCase;
        Relay relayVal = relayCase;
        DRep drepVal = drepCase;
        ProtocolParamUpdate ppuVal = ppuCase;

        byte[] poolBytes = EncodePoolWithRelays(RelayWire);
        PoolRegistration pool = PoolRegistration.Read(poolBytes);
        _ = pool.Relays; // Warm CborCodecCache.GetReader<Relay>() outside measured block.

        int sink = 0;
        object? boxed = null;

        static int SwitchNonce(Nonce n) => n switch
        {
            NonceWithHash h => h.Tag + h.Hash.AsSpan().Length,
            NonceWithoutHash w => w.Tag,
            null => -1
        };
        static int SwitchTarget(Target t) => t switch
        {
            StakeCredentials s => s.Raw.Length,
            OtherAccountingPot o => (int)o.Amount,
            null => -1
        };
        static int SwitchRelay(Relay r) => r switch
        {
            SingleHostAddr a => a.Tag + (a.Port ?? 0),
            SingleHostName s => s.Tag,
            MultiHostName m => m.Tag,
            null => -1
        };
        static int SwitchDRep(DRep d) => d switch
        {
            DRepAddrKeyHash k => k.Tag,
            DRepScriptHash s => s.Tag,
            Abstain a => a.Tag,
            DRepNoConfidence c => c.Tag,
            null => -1
        };
        static int SwitchPpu(ProtocolParamUpdate p) => p switch
        {
            ConwayProtocolParamUpdate c => c.Raw.Length,
            BabbageProtocolParamUpdate b => b.Raw.Length,
            DijkstraProtocolParamUpdate d => d.Raw.Length,
            null => -1
        };

        // A union read allocates exactly the box of the case it returns, as 1.7.14's interface read did.
        AssertOneCaseBox(() => sink = Nonce.Read(NonceWire).Raw.Length, () => boxed = NonceWithHash.Read(NonceWire));
        AssertOneCaseBox(() => sink = Target.Read(TargetWire).Raw.Length, () => boxed = OtherAccountingPot.Read(TargetWire));
        AssertOneCaseBox(() => sink = Relay.Read(RelayWire).Raw.Length, () => boxed = SingleHostAddr.Read(RelayWire));
        AssertOneCaseBox(() => sink = DRep.Read(DRepWire).Raw.Length, () => boxed = Abstain.Read(DRepWire));
        AssertOneCaseBox(() => sink = ProtocolParamUpdate.Read(PpuWire).Raw.Length, () => boxed = ConwayProtocolParamUpdate.Read(PpuWire));

        // Putting a prepared case into a union allocates exactly the case's box.
        AssertOneCaseBox(() => { Nonce x = nonceCase; sink = x.Raw.Length; }, () => boxed = nonceCase);
        AssertOneCaseBox(() => { Target x = targetCase; sink = x.Raw.Length; }, () => boxed = targetCase);
        AssertOneCaseBox(() => { Relay x = relayCase; sink = x.Raw.Length; }, () => boxed = relayCase);
        AssertOneCaseBox(() => { DRep x = drepCase; sink = x.Raw.Length; }, () => boxed = drepCase);
        AssertOneCaseBox(() => { ProtocolParamUpdate x = ppuCase; sink = x.Raw.Length; }, () => boxed = ppuCase);

        // A switch and a read of Value allocate nothing: the case is already held.
        Assert.Equal(0, Bytes(() => sink = SwitchNonce(nonceVal)));
        Assert.Equal(0, Bytes(() => sink = SwitchTarget(targetVal)));
        Assert.Equal(0, Bytes(() => sink = SwitchRelay(relayVal)));
        Assert.Equal(0, Bytes(() => sink = SwitchDRep(drepVal)));
        Assert.Equal(0, Bytes(() => sink = SwitchPpu(ppuVal)));
        Assert.Equal(0, Bytes(() => sink = nonceVal.Value is null ? 0 : 1));
        Assert.Equal(0, Bytes(() => sink = drepVal.Value is null ? 0 : 1));

        // Exhaustive switch statements on default(Union) and all 4 DRep variants + extensions = 0 B.
        byte[] drepHash = new byte[28];
        DRep drepKey = DRepAddrKeyHash.Create(0, new KeyHash(drepHash));
        DRep drepScript = DRepScriptHash.Create(1, new ScriptHash(drepHash));
        DRep drepNoConf = DRepNoConfidence.Create(3);
        Assert.Equal(-1, SwitchNonce(default));
        Assert.Equal(-1, SwitchTarget(default));
        Assert.Equal(-1, SwitchRelay(default));
        Assert.Equal(-1, SwitchDRep(default));
        Assert.Equal(-1, SwitchPpu(default));
        Assert.Equal(0, Bytes(() => sink = SwitchNonce(default)));
        Assert.Equal(0, Bytes(() => sink = SwitchTarget(default)));
        Assert.Equal(0, Bytes(() => sink = SwitchRelay(default)));
        Assert.Equal(0, Bytes(() => sink = SwitchDRep(default)));
        Assert.Equal(0, Bytes(() => sink = SwitchPpu(default)));
        Assert.Equal(0, Bytes(() => sink = SwitchDRep(drepKey) + SwitchDRep(drepScript) + SwitchDRep(drepNoConf)));
        Assert.Equal(0, Bytes(() => sink = drepKey.Tag + drepScript.Tag + drepVal.Tag + drepNoConf.Tag));
        Assert.Equal(0, Bytes(() => sink = (drepKey.KeyHash?.AsSpan().Length ?? 0) + (drepScript.KeyHash?.AsSpan().Length ?? 0) + (drepVal.KeyHash?.AsSpan().Length ?? 0) + (drepNoConf.KeyHash?.AsSpan().Length ?? 0) + (default(DRep).KeyHash?.AsSpan().Length ?? 0)));

        // CborList<Relay> foreach allocates one case box per element (the pool holds one relay).
        AssertOneCaseBox(
            () => { int acc = 0; foreach (Relay r in pool.Relays) { acc += SwitchRelay(r); } sink = acc; },
            () => boxed = SingleHostAddr.Read(RelayWire));

        // Positive control: boxing the union itself allocates, so the zero results above can fail.
        Assert.True(Bytes(() => boxed = drepVal) >= 24, "Boxing the union allocated less than a box.");
        Assert.NotNull(boxed);
        _ = sink;
    }

    private static byte[] EncodePoolWithRelays(byte[] relayItem)
    {
        ArrayBufferWriter<byte> buf = new();
        SAIB.Cbor.Serialization.CborWriter w = new(buf);
        w.WriteBeginArray(10);
        w.WriteInt32(3);
        w.WriteByteString(new byte[28]);
        w.WriteByteString(new byte[32]);
        w.WriteUInt64(0);
        w.WriteUInt64(0);
        w.WriteSemanticTag(30);
        w.WriteBeginArray(2);
        w.WriteUInt64(1);
        w.WriteUInt64(100);
        w.WriteByteString(new byte[29]);
        w.WriteBeginArray(0);
        w.WriteBeginArray(1);
        buf.Write(relayItem);
        w.WriteNull();
        return buf.WrittenSpan.ToArray();
    }

    [Fact]
    public void IndependentOracleFreshRebuildMatchesWireBytesAcrossAllFiveUnions()
    {
        // 1. Nonce (allegra.cddl:262).
        byte[] nonce0 = Convert.FromHexString("8100");
        byte[] nonce1 = Convert.FromHexString("82015820" + new string('A', 64));
        Nonce n0 = Nonce.Read(nonce0);
        Nonce n1 = Nonce.Read(nonce1);
        NonceWithoutHash n0Case = Assert.IsType<NonceWithoutHash>(n0.Value);
        NonceWithHash n1Case = Assert.IsType<NonceWithHash>(n1.Value);
        Assert.Equal(nonce0, CborSerializer.Serialize(new Nonce(NonceWithoutHash.Create(n0Case.Tag))));
        Assert.Equal(nonce1, CborSerializer.Serialize(new Nonce(NonceWithHash.Create(n1Case.Tag, n1Case.Hash))));

        // 2. Target via MoveInstantaneousReward (allegra.cddl:223, incl. negative delta_coin).
        byte[] mirPotWire = Convert.FromHexString("82001A000F4240");
        MoveInstantaneousReward mirPot = MoveInstantaneousReward.Read(mirPotWire);
        OtherAccountingPot potCase = Assert.IsType<OtherAccountingPot>(mirPot.Target.Value);
        Assert.Equal(mirPotWire, CborSerializer.Serialize(MoveInstantaneousReward.Create(
            mirPot.Source, new Target(OtherAccountingPot.Create(potCase.Amount)))));

        byte[] mirCredsWire = Convert.FromHexString("8201A28200581C" + new string('1', 56) + "1903E88201581C" + new string('2', 56) + "3863");
        MoveInstantaneousReward mirCreds = MoveInstantaneousReward.Read(mirCredsWire);
        StakeCredentials creds = Assert.IsType<StakeCredentials>(mirCreds.Target.Value);
        Assert.Equal(mirCredsWire, CborSerializer.Serialize(MoveInstantaneousReward.Create(
            mirCreds.Source, new Target(StakeCredentials.Create(creds.Value)))));

        // 3. Relay (Pallas alonzo2.block + 4-field non-null IPv6 SingleHostAddr + ledger/conway.cbor).
        byte[] alonzoRelay = Convert.FromHexString("84001917704447F4A4CDF6");
        SingleHostAddr rAddr = Assert.IsType<SingleHostAddr>(Relay.Read(alonzoRelay).Value);
        Assert.Equal(0, rAddr.Tag);
        Assert.Equal(6000, rAddr.Port);
        Assert.Equal([0x47, 0xF4, 0xA4, 0xCD], rAddr.Ipv4!.Value.ToArray());
        Assert.Null(rAddr.Ipv6);
        byte[] rebuiltAlonzo = CborSerializer.Serialize(new Relay(SingleHostAddr.Create(rAddr.Tag, rAddr.Port, rAddr.Ipv4, rAddr.Ipv6)));
        SingleHostAddr rebuiltAddr = Assert.IsType<SingleHostAddr>(Relay.Read(rebuiltAlonzo).Value);
        Assert.Equal(rAddr.Ipv4!.Value.ToArray(), rebuiltAddr.Ipv4!.Value.ToArray());

        byte[] ipv6Relay = Convert.FromHexString("8400190BB9447F00000150" + new string('1', 32));
        SingleHostAddr fullAddr = Assert.IsType<SingleHostAddr>(Relay.Read(ipv6Relay).Value);
        Assert.Equal(ipv6Relay, CborSerializer.Serialize(new Relay(SingleHostAddr.Create(fullAddr.Tag, fullAddr.Port, fullAddr.Ipv4, fullAddr.Ipv6))));

        // 4. DRep & ProtocolParamUpdate from ledger/conway.cbor, ledger/babbage.cbor, and X7CliGoldens.json.
        byte[] conwayTxBytes = VerifiedOracle("TestData/X8Sources/ledger/conway.cbor", "af8e6ddbe10cf726dd56ffb41a92830bca723954c287413a4c1077774d5679b3");
        PostMaryTransaction conwayTx = Assert.IsType<PostMaryTransaction>(Transaction.Read(conwayTxBytes, Era.Conway).Value);
        ConwayTransactionBody conwayBody = Assert.IsType<ConwayTransactionBody>(conwayTx.Body.Value);
        int drepCount = 0;
        int relayCount = 0;
        int proposalCount = 0;
        if (conwayBody.Certificates is { } certs)
        {
            foreach (Certificate cert in certs)
            {
                if (cert.DRep is { } drep)
                {
                    drepCount++;
                    DRep rebuilt = drep switch
                    {
                        DRepAddrKeyHash k => DRepAddrKeyHash.Create(k.Tag, k.KeyHash),
                        DRepScriptHash s => DRepScriptHash.Create(s.Tag, s.ScriptHash),
                        Abstain a => Abstain.Create(a.Tag),
                        DRepNoConfidence nc => DRepNoConfidence.Create(nc.Tag),
                        null => throw new InvalidOperationException()
                    };
                    Assert.Equal(drep.Raw.ToArray(), CborSerializer.Serialize(rebuilt));
                }
                if (cert is PoolRegistration reg)
                {
                    foreach (Relay relay in reg.Relays)
                    {
                        relayCount++;
                        Relay rebuilt = relay switch
                        {
                            SingleHostAddr a => SingleHostAddr.Create(a.Tag, a.Port, a.Ipv4, a.Ipv6),
                            SingleHostName s => SingleHostName.Create(s.Tag, s.DnsName, s.Port),
                            MultiHostName m => MultiHostName.Create(m.Tag, m.DnsName),
                            null => throw new InvalidOperationException()
                        };
                        Assert.Equal(relay.Raw.ToArray(), CborSerializer.Serialize(rebuilt));
                    }
                }
            }
        }
        if (conwayBody.ProposalProcedures is { } proposals)
        {
            foreach (ProposalProcedure prop in proposals)
            {
                if (prop.GovAction is ParameterChangeAction pca)
                {
                    proposalCount++;
                    ProtocolParamUpdate rebuilt = pca.ProtocolParamUpdate switch
                    {
                        ConwayProtocolParamUpdate c => ConwayProtocolParamUpdate.Create(
                            c.MinFeeA, c.MinFeeB, c.MaxBlockBodySize, c.MaxTransactionSize, c.MaxBlockHeaderSize,
                            c.KeyDeposit, c.PoolDeposit, c.MaxEpoch, c.NOpt, c.PoolPledgeInfluence, c.ExpansionRate,
                            c.TreasuryGrowthRate, c.MinPoolCost, c.AdaPerUtxoByte, c.CostModels, c.ExecutionCosts,
                            c.MaxTxExUnits, c.MaxBlockExUnits, c.MaxValueSize, c.CollateralPercentage, c.MaxCollateralInputs,
                            c.PoolVotingThresholds, c.DRepVotingThresholds, c.MinCommitteeSize, c.CommitteeTermLimit,
                            c.GovActionLifetime, c.GovActionDeposit, c.DRepDeposit, c.DRepInactivityPeriod,
                            c.MinFeeRefScriptCostPerByte),
                        BabbageProtocolParamUpdate b => BabbageProtocolParamUpdate.Create(
                            b.MinFeeA, b.MinFeeB, b.MaxBlockBodySize, b.MaxTransactionSize, b.MaxBlockHeaderSize,
                            b.KeyDeposit, b.PoolDeposit, b.MaxEpoch, b.NOpt, b.PoolPledgeInfluence, b.ExpansionRate,
                            b.TreasuryGrowthRate, b.ProtocolVersion, b.MinPoolCost,
                            b.AdaPerUtxoByte, b.CostModels, b.ExecutionCosts, b.MaxTxExUnits, b.MaxBlockExUnits,
                            b.MaxValueSize, b.CollateralPercentage, b.MaxCollateralInputs),
                        DijkstraProtocolParamUpdate => throw new InvalidOperationException(),
                        null => throw new InvalidOperationException()
                    };
                    Assert.Equal(pca.ProtocolParamUpdate.Raw.ToArray(), CborSerializer.Serialize(rebuilt));
                }
            }
        }
        Assert.True(drepCount > 0);
        Assert.True(relayCount > 0);
        Assert.True(proposalCount > 0);

        int babbagePpuCount = 0;
        byte[] babbageTxBytes = VerifiedOracle("TestData/X8Sources/ledger/babbage.cbor", "df17f7472a16c1c03add8a396633499b34f4bb900da4eb4a42bb76de355801cc");
        PostMaryTransaction babbageTx = Assert.IsType<PostMaryTransaction>(Transaction.Read(babbageTxBytes, Era.Babbage).Value);
        if (Assert.IsType<BabbageTransactionBody>(babbageTx.Body.Value).Update is { } update)
        {
            foreach (ProtocolParamUpdate ppu in update.ProposedProtocolParameterUpdates.Value.Values)
            {
                babbagePpuCount++;
                Assert.True(ppu is not null);
                Assert.Equal(ppu.Raw.ToArray(), CborSerializer.Serialize(ppu));
            }
        }
        Assert.True(babbagePpuCount > 0);

        using JsonDocument goldenDoc = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "TestData", "X7CliGoldens.json")));
        JsonElement cliConway = goldenDoc.RootElement.GetProperty("rows").EnumerateArray().Single(r => r.GetProperty("id").GetString() == "ledger-conway");
        byte[] cliTxBytes = Convert.FromHexString(cliConway.GetProperty("cborHex").GetString()!);
        PostMaryTransaction cliTx = Assert.IsType<PostMaryTransaction>(Transaction.Read(cliTxBytes, Era.Conway).Value);
        Assert.NotNull(cliTx.Body.Value);
    }

    private static byte[] VerifiedOracle(string relativePath, string expectedSha256) =>
        FreshReencodeTests.Verified(Path.Combine(FreshReencodeTests.RepositoryRoot(), "src", "Chrysalis.Codec.Test", relativePath), expectedSha256);

    [Fact]
    public void EveryOfficialUnionInCodecTriggersCS8509WhenAnyCaseOmitted()
    {
        Assembly codecAsm = typeof(CborSerializer).Assembly;
        Type[] officialUnions =
        [
            .. codecAsm.GetTypes()
                .Where(static t => t.IsValueType && t.GetCustomAttributesData()
                    .Any(static a => a.AttributeType.FullName == "System.Runtime.CompilerServices.UnionAttribute"))
                .OrderBy(static t => t.Name, StringComparer.Ordinal)
        ];
        Assert.Equal(["AccountBalanceInterval", "AuxiliaryData", "Block", "BlockHeaderBody", "ByronSignatureData", "ByronSignatureDelegation", "ByronSscPayload", "ByronSscProof", "CborOption`1", "CborPrimitive", "Certificate", "Credential", "DRep", "DatumOption", "GovAction", "Guard", "MetadatumInt", "MultiAsset", "NativeScript", "Nonce", "OutputValue", "PlutusBigInt", "PlutusBool", "PlutusData", "ProtocolParamUpdate", "Redeemers", "Referenced`1", "Relay", "Script", "Target", "TokenBundle", "Transaction", "TransactionBody", "TransactionMetadatum", "TransactionOutput", "TransactionWitnessSet"], [.. officialUnions.Select(static t => t.Name)]);

        string platformAssemblies = AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES") as string
            ?? throw new InvalidOperationException("Missing TRUSTED_PLATFORM_ASSEMBLIES.");
        MetadataReference[] refs =
        [
            .. platformAssemblies.Split(Path.PathSeparator)
                .Append(codecAsm.Location)
                .Distinct(StringComparer.Ordinal)
                .Select(static path => (MetadataReference)MetadataReference.CreateFromFile(path))
        ];
        CSharpParseOptions parseOptions = new(LanguageVersion.Latest);

        foreach (Type type in officialUnions)
        {
            Type unionType = type.IsGenericTypeDefinition ? type.MakeGenericType(typeof(int)) : type;
            string[] caseNames =
            [
                .. unionType.GetConstructors(BindingFlags.Public | BindingFlags.Instance)
                    .Where(static c => c.GetParameters().Length == 1)
                    .Select(static c => CSharpTypeName(c.GetParameters()[0].ParameterType))
                    .OrderBy(static n => n, StringComparer.Ordinal)
            ];
            Assert.NotEmpty(caseNames);

            string BuildSwitch(IEnumerable<string> includedCases, bool includeNull)
            {
                string arms = string.Join("\n            ", includedCases.Select(static (c, i) => $"{c} => {i},"));
                if (includeNull)
                {
                    arms += "\n            null => -1";
                }
                return $$"""
                    #nullable enable
                    using System;
                    namespace SwitchAudit;
                    public static class Probe
                    {
                        public static int Classify({{CSharpTypeName(unionType)}} value) => value switch
                        {
                            {{arms}}
                        };
                    }
                    """;
            }

            // Complete switch (all cases + null) produces 0 CS8509 diagnostics.
            CSharpCompilation fullComp = CSharpCompilation.Create("FullSwitch_" + unionType.Name,
                [CSharpSyntaxTree.ParseText(BuildSwitch(caseNames, includeNull: true), parseOptions, cancellationToken: CancellationToken.None)],
                refs, new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
            Diagnostic[] fullExhaustive = [.. fullComp.GetDiagnostics(cancellationToken: CancellationToken.None).Where(static d => d.Id == "CS8509")];
            Assert.Empty(fullExhaustive);

            // Omitting each case one by one triggers CS8509 naming the omitted case.
            foreach (string omitted in caseNames)
            {
                CSharpCompilation partialComp = CSharpCompilation.Create("MissingSwitch_" + unionType.Name,
                    [CSharpSyntaxTree.ParseText(BuildSwitch(caseNames.Where(c => c != omitted), includeNull: true), parseOptions, cancellationToken: CancellationToken.None)],
                    refs, new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
                Diagnostic diag = Assert.Single(partialComp.GetDiagnostics(cancellationToken: CancellationToken.None), static d => d.Id == "CS8509");
                string name = omitted.Split('<')[0];
                string shortName = name[(name.LastIndexOf('.', StringComparison.Ordinal) + 1)..];
                Assert.Contains(shortName, diag.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
            }


        }
    }

    [Fact]
    public void ExtensionsHandleAllCasesAndDefaultContract()
    {
        Assert.True(default(PlutusData).Raw.IsEmpty);
        PlutusData datum = PlutusUint64.Create(1);
        Assert.Equal(new byte[] { 1 }, datum.Raw.ToArray());
        _ = Assert.Throws<CborValidationException>(() => default(OutputValue).Lovelace);
        _ = Assert.Throws<CborValidationException>(() => default(OutputValue).WithLovelace(1));
        _ = Assert.Throws<CborValidationException>(() => default(OutputValue).ToAssetDictionary());
        _ = Assert.Throws<CborValidationException>(() => default(DatumOption).Option);
        Assert.Empty(default(OutputValue).MultiAsset());
        Assert.Empty(default(Redeemers).ToList());
        Assert.True(default(DatumOption).Data.IsEmpty);

        byte[] hash = new byte[28];
        hash[0] = 0xAA;
        DRep addr = DRepAddrKeyHash.Create(0, new KeyHash(hash));
        DRep script = DRepScriptHash.Create(1, new ScriptHash(hash));
        DRep abstain = Abstain.Create(2);
        DRep noConf = DRepNoConfidence.Create(3);
        DRep empty = default;

        Assert.Equal(0, addr.Tag);
        Assert.Equal(1, script.Tag);
        Assert.Equal(2, abstain.Tag);
        Assert.Equal(3, noConf.Tag);
        _ = Assert.Throws<CborValidationException>(() => empty.Tag);

        Assert.Equal(hash, addr.KeyHash!.Value.ToArray());
        Assert.Equal(hash, script.KeyHash!.Value.ToArray());
        Assert.Null(abstain.KeyHash);
        Assert.Null(noConf.KeyHash);
        Assert.Null(empty.KeyHash);

        Credential cred = Credential.Create(0, new Hash28(hash));
        Certificate voteCert = VoteDelegCert.Create(9, cred, abstain);
        Certificate svCert = StakeVoteDelegCert.Create(10, cred, new PoolId(hash), addr);
        Certificate vrCert = VoteRegDelegCert.Create(12, cred, script, 500);
        Certificate svrCert = StakeVoteRegDelegCert.Create(13, cred, new PoolId(hash), noConf, 500);
        Certificate nonVoteCert = StakeRegistration.Create(0, cred);

        Assert.True(voteCert.DRep is Abstain);
        Assert.True(svCert.DRep is DRepAddrKeyHash);
        Assert.True(vrCert.DRep is DRepScriptHash);
        Assert.True(svrCert.DRep is DRepNoConfidence);
        Assert.Null(nonVoteCert.DRep);

        const string children = "820400820501";
        (string Name, string Wire)[] composites =
        [
            ("ScriptAll/definite", "820182" + children),
            ("ScriptAll/indefinite", "82019F" + children + "FF"),
            ("ScriptAny/definite", "820282" + children),
            ("ScriptAny/indefinite", "82029F" + children + "FF"),
            ("ScriptNOfK/definite", "83030182" + children),
            ("ScriptNOfK/indefinite", "8303019F" + children + "FF")
        ];
        Assert.Multiple(
        [
            () => Assert.Equal((nameof(InfoAction), 6), (nameof(InfoAction), GovAction.Read(new byte[] { 0x81, 6 }).Type)),
            .. composites.Select<(string Name, string Wire), Action>(row => () => Assert.Equal((row.Name, children),
                (row.Name, string.Concat(NativeScript.Read(Convert.FromHexString(row.Wire)).Scripts.Select(c => Convert.ToHexString(c.Raw.Span)))))),
            () => _ = Assert.Throws<CborValidationException>(() => default(Certificate).Tag),
            () => _ = Assert.Throws<CborValidationException>(() => default(GovAction).Type),
            () => _ = Assert.Throws<CborValidationException>(() => default(NativeScript).Tag),
            () => _ = Assert.Throws<CborValidationException>(() => default(AuxiliaryData).Metadata)
        ]);
    }

    [Fact]
    public void AuxiliaryDataMatchesItsCaseReaderForIndefiniteLists()
    {
        Assert.Multiple(
            () => CheckRefused("9FA080", "end of input"),
            () => CheckRefused("9FA08000FF", "unsigned integer"),
            () => Check("9FA080FF"),
            () => _ = Assert.Throws<CborDecodeException>(() => AuxiliaryData.Read(Convert.FromHexString("83A08000"))));

        static void CheckRefused(string hex, string actual)
        {
            byte[] wire = Convert.FromHexString(hex);
            CborDecodeException direct = Assert.Throws<CborDecodeException>(() => ShelleyMaAuxiliaryData.Read(wire));
            CborDecodeException union = Assert.Throws<CborDecodeException>(() => AuxiliaryData.Read(wire));
            Assert.Equal((3, "end of indefinite array", actual), (direct.Offset, direct.Expected, direct.Actual));
            Assert.Equal((direct.Offset, direct.Expected, direct.Actual), (union.Offset, union.Expected, union.Actual));
        }

        static void Check(string hex)
        {
            byte[] wire = Convert.FromHexString(hex);
            ShelleyMaAuxiliaryData expected = ShelleyMaAuxiliaryData.Read(wire, out int caseConsumed);
            AuxiliaryData actual = AuxiliaryData.Read(wire, out int unionConsumed);
            Assert.Equal((hex, caseConsumed, Convert.ToHexString(expected.Raw.Span)), (hex, unionConsumed, Convert.ToHexString(actual.Raw.Span)));
        }
    }
}
