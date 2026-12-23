using Chrysalis.Codec.Types;
using Chrysalis.Codec.Types.Cardano.Core;
using Chrysalis.Codec.Types.Cardano.Core.Certificates;
using Chrysalis.Codec.Types.Cardano.Core.Common;
using Chrysalis.Codec.Types.Cardano.Core.Governance;
using Chrysalis.Codec.Types.Cardano.Core.Protocol;
using Chrysalis.Codec.Types.Cardano.Core.Scripts;
using Chrysalis.Codec.Types.Cardano.Core.Transaction;

namespace Chrysalis.Codec.Test;

// Read API, phase B (X19-REST). The third part of Facade: one accessor per line, so the facts below reach the facade only here.
internal static partial class Facade
{
    internal static long WalkAuxiliaryPlutusScripts(AuxiliaryData data, int version)
    {
        long n = 0;
        if (version == 1 && data.PlutusV1Scripts is { } v1) { foreach (ReadOnlyMemory<byte> item in v1) { n += item.Span[0]; } }
        if (version == 2 && data.PlutusV2Scripts is { } v2) { foreach (ReadOnlyMemory<byte> item in v2) { n += item.Span[0]; } }
        if (version == 3 && data.PlutusV3Scripts is { } v3) { foreach (ReadOnlyMemory<byte> item in v3) { n += item.Span[0]; } }
        if (version == 4 && data.PlutusV4Scripts is { } v4) { foreach (ReadOnlyMemory<byte> item in v4) { n += item.Span[0]; } }
        return n;
    }

    internal static long WalkAuxiliaryNativeScripts(AuxiliaryData data)
    {
        long n = 0;
        if (data.NativeScripts is { } list) { foreach (NativeScript item in list) { n += item.Raw.Length; } }
        return n;
    }

    internal static long WalkChildScripts(NativeScript script)
    {
        long n = 0;
        foreach (NativeScript child in script.Scripts) { n += child.Raw.Length; }
        return n;
    }

    internal static KeyHash AddressKeyHash(NativeScript script) => script.KeyHash;
    internal static long N(NativeScript script) => script.N;
    internal static ulong SlotOf(NativeScript script) => script.Slot;
    internal static Credential? DRepCredentialOf(Certificate certificate) => certificate.DRepCredential;
    internal static ulong? CoinOf(Certificate certificate) => certificate.Coin;
    internal static Anchor? AnchorOf(Certificate certificate) => certificate.Anchor;
    internal static GovActionId? GovActionIdOf(GovAction action) => action.ActionId;
    internal static ScriptHash? PolicyHashOf(GovAction action) => action.PolicyHash;
    internal static int OptionOf(DatumOption option) => option.Option;
    internal static ReadOnlyMemory<byte> DataOf(DatumOption option) => option.Data;
}

public class ReadApiPhaseBTests
{
    // Hand-written from the CDDL: a script_pubkey is [0, addr_keyhash], script_all is [1, [* native_script]], and alonzo_auxiliary_data is tag 259 over a map whose
    // keys 1 to 4 hold one item each (a native script, then one script of each Plutus version) and key 5 one Plutus V4 script. Expected values are read from these bytes.
    private static string PubKey(char digit) => "8200" + "581C" + new string(digit, 56);

    private static readonly byte[] AuxiliaryWire =
        Convert.FromHexString("D90103A5" + "01" + "81" + PubKey('1') + "02" + "8141A1" + "03" + "8141A2" + "04" + "8141A3" + "05" + "8141A4");

    private static readonly byte[] ScriptAllWire = Convert.FromHexString("8201" + "82" + PubKey('1') + PubKey('2'));

    private static byte[] Filled(char digit, int length) => Convert.FromHexString(new string(digit, length * 2));

    // The walk of the model's own member: one case box per element.
    private static long Floor(CborList<NativeScript> list)
    {
        long n = 0;
        foreach (NativeScript item in list) { n += item.Raw.Length; }
        return n;
    }

    // The four lists of plain elements (Plutus V1 to V4) are `CborList` values: walking one allocates nothing.
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    public void PhaseBListsOfPlainElementsAllocateNothing(int version)
    {
        AuxiliaryData data = AuxiliaryData.Read(AuxiliaryWire);
        Assert.Equal(0xA0L + version, Facade.WalkAuxiliaryPlutusScripts(data, version));
        long sink = 0;
        Assert.Equal(0L, AllocationAssert.Measure(() => sink += Facade.WalkAuxiliaryPlutusScripts(data, version), () => sink += Facade.WalkAuxiliaryPlutusScripts(data, version)));
        Assert.True(sink > 0);
    }

    // The two lists of union elements allocate what a walk of the model's own member allocates: the case box of each element, and nothing for the list.
    [Fact]
    public void PhaseBListsOfUnionElementsAllocateOnlyTheirCaseBoxes()
    {
        AuxiliaryData data = AuxiliaryData.Read(AuxiliaryWire);
        NativeScript all = NativeScript.Read(ScriptAllWire);
        PostAlonzoAuxiliaryDataMap map = Assert.IsType<PostAlonzoAuxiliaryDataMap>(data.Value);
        ScriptAll allCase = Assert.IsType<ScriptAll>(all.Value);
        (Func<long> Walk, Func<long> Floor)[] rows = [(() => Facade.WalkAuxiliaryNativeScripts(data), () => Floor(map.NativeScripts!.Value)), (() => Facade.WalkChildScripts(all), () => Floor(allCase.Scripts))];
        foreach ((Func<long> walk, Func<long> floor) in rows)
        {
            Assert.True(floor() > 0);
            Assert.Equal(floor(), walk());
            long sink = 0;
            long floorBytes = AllocationAssert.Measure(() => sink += floor(), () => sink += floor());
            Assert.True(floorBytes > 0);
            Assert.Equal(floorBytes, AllocationAssert.Measure(() => sink += walk(), () => sink += walk()));
            Assert.True(sink > 0);
        }
    }

    // One namespace: no public type of the codec assembly is left under Chrysalis.Codec.Extensions.
    [Fact]
    public void FacadeHasOneNamespace() => Assert.Empty(typeof(CborList<>).Assembly.GetExportedTypes()
        .Where(static type => type.Namespace?.StartsWith("Chrysalis.Codec.Extensions", StringComparison.Ordinal) is true).Select(static type => type.FullName));

    // The answers the move keeps: each member reads its case's value, answers null or empty where the case has none, and the three native-script members
    // refuse every other kind, and a default script, with NotSupportedException.
    [Fact]
    public void PhaseBAnswersAreKept()
    {
        NativeScript key = NativeScript.Read(Convert.FromHexString(PubKey('1')));
        NativeScript all = NativeScript.Read(ScriptAllWire);
        NativeScript nOfK = NativeScript.Read(Convert.FromHexString("8303" + "02" + "80"));
        NativeScript before = NativeScript.Read(Convert.FromHexString("8204" + "1864"));
        NativeScript after = NativeScript.Read(Convert.FromHexString("8205" + "18C8"));
        Assert.Equal((new string('1', 56), 2L, 100UL, 200UL), (Facade.AddressKeyHash(key).ToString(), Facade.N(nOfK), Facade.SlotOf(before), Facade.SlotOf(after)));
        foreach (NativeScript other in (NativeScript[])[all, nOfK, before, after, default]) { _ = Assert.Throws<NotSupportedException>(() => Facade.AddressKeyHash(other)); }
        foreach (NativeScript other in (NativeScript[])[key, all, before, after, default]) { _ = Assert.Throws<NotSupportedException>(() => Facade.N(other)); }
        foreach (NativeScript other in (NativeScript[])[key, all, nOfK, default]) { _ = Assert.Throws<NotSupportedException>(() => Facade.SlotOf(other)); }
        Assert.Equal(0L, Facade.WalkChildScripts(key) + Facade.WalkChildScripts(default));

        Credential credential = Credential.Create(0, new Hash28(Filled('3', 28)));
        Anchor anchor = Anchor.Create("https://example.invalid", new Hash32(Filled('4', 32)));
        Certificate registered = RegDrepCert.Create(credential, 500, anchor);
        Certificate plain = StakeRegistration.Create(credential);
        Assert.Equal((new string('3', 56), 500UL, "https://example.invalid", new string('4', 64)),
            (Facade.DRepCredentialOf(registered)!.Value.Hash.ToString(), Facade.CoinOf(registered), Facade.AnchorOf(registered)!.Value.Url, Facade.AnchorOf(registered)!.Value.ContentHash.ToString()));
        Assert.Equal((null, null, null), (Facade.DRepCredentialOf(plain), Facade.CoinOf(plain), Facade.AnchorOf(plain)));
        Assert.Equal(new Uri("https://example.invalid"), anchor.ToUri());
        Assert.Null(Anchor.Create("not a uri", anchor.ContentHash).ToUri());

        GovAction change = ParameterChangeAction.Create(ProtocolParamUpdate.Read((byte[])[0xA0]), GovActionId.Create(new TxId(Filled('5', 32)), 7), new ScriptHash(Filled('6', 28)));
        GovAction info = InfoAction.Create();
        Assert.Equal((new string('5', 64), 7UL, new string('6', 56)), (Facade.GovActionIdOf(change)!.Value.TransactionId.ToString(), Facade.GovActionIdOf(change)!.Value.GovActionIndex, Facade.PolicyHashOf(change)!.Value.ToString()));
        Assert.Equal((null, null), (Facade.GovActionIdOf(info), Facade.PolicyHashOf(info)));

        byte[] inline = [0x41, 0x2A];
        DatumOption hashed = DatumHashOption.Create(new DatumHash(Filled('7', 32)));
        DatumOption embedded = InlineDatumOption.Create(new CborEncodedValue(inline));
        Assert.Equal((0, 1, "412A", true), (Facade.OptionOf(hashed), Facade.OptionOf(embedded), ReadApiFixtures.Hex(Facade.DataOf(embedded)), Facade.DataOf(hashed).IsEmpty));
    }
}
