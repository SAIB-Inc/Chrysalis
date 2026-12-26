using System.Text.Json;
using Chrysalis.Codec.Serialization;
using Chrysalis.Codec.Types.Cardano.Core.Header;
using SAIB.Cbor.Serialization;

namespace Chrysalis.Codec.Test;

public class HeaderBodyUnionTests
{
    private const string Union = "Chrysalis.Codec.Types.Cardano.Core.Header.BlockHeaderBody";

    [Theory]
    [InlineData("shelley1.block", true)]
    [InlineData("allegra1.block", true)]
    [InlineData("mary1.block", true)]
    [InlineData("alonzo.block", true)]
    [InlineData("babbage.block", false)]
    [InlineData("conway.block", false)]
    [InlineData("preprod-conway.block.cbor", false)]
    public void BothHeaderBodyCasesDecodeThroughTheUnion(string file, bool alonzo)
    {
        (byte[] header, byte[] body) = HeaderParts(file);
        CborReader fields = new(body);
        fields.ReadBeginArray();
        Assert.Equal(alonzo ? 15 : 10, fields.ReadSize());
        ulong number = fields.ReadUInt64();
        ulong slot = fields.ReadUInt64();
        byte[]? previous = fields.Buffer[0] == 0xF6 ? null : fields.ReadByteString().ToArray();

        BlockHeaderBody decoded = BlockHeaderBody.Read(body, out int consumed);
        Assert.IsType(alonzo ? typeof(AlonzoHeaderBody) : typeof(BabbageHeaderBody), decoded.Value);
        Assert.Equal(body.Length, consumed);
        Assert.Equal(body, decoded.Raw.ToArray());
        Assert.Equal((number, slot), (decoded.BlockNumber, decoded.Slot));
        Assert.Equal(previous, decoded.PrevHash?.ToArray());
        byte[] nullPrevious = Definite([.. Items(body).Select((item, index) => index == 2 ? [0xF6] : item)]);
        Assert.Equal(nullPrevious, decoded switch
        {
            AlonzoHeaderBody a => AlonzoHeaderBody.Create(a.BlockNumber, a.Slot, a.IssuerVkey, a.VrfVkey, a.NonceVrf, a.LeaderVrf, a.BodySize, a.BodyHash,
                a.OperationalCertHotVkey, a.OperationalCertSequenceNumber, a.OperationalCertKesPeriod, a.OperationalCertSigma, a.ProtocolMajor, a.ProtocolMinor).Raw.ToArray(),
            BabbageHeaderBody b => BabbageHeaderBody.Create(b.BlockNumber, b.Slot, b.IssuerVkey, b.VrfVkey, b.VrfResult, b.BodySize, b.BodyHash, b.OperationalCert, b.ProtocolVersion).Raw.ToArray(),
            _ => throw new InvalidOperationException("Unexpected header body.")
        });
        BlockHeaderBody viaHeader = CborSerializer.Deserialize<BlockHeader>(header).HeaderBody;
        Assert.IsType(decoded.Value!.GetType(), viaHeader.Value);
        Assert.Equal(body, viaHeader.Raw.ToArray());
        using JsonDocument manifest = JsonDocument.Parse(File.ReadAllText(TestData("unknown-era-manifest.json")));
        foreach (JsonElement golden in manifest.RootElement.EnumerateArray().Where(row => row.GetProperty("path").GetString() == file && row.TryGetProperty("slot", out _)))
        {
            Assert.Equal(golden.GetProperty("slot").GetUInt64(), slot);
        }
    }

    [Theory]
    [InlineData("shelley1.block", -1)]
    [InlineData("shelley1.block", 1)]
    [InlineData("preprod-conway.block.cbor", -1)]
    [InlineData("preprod-conway.block.cbor", 3)]
    public void WrongLengthHeaderBodyFailsAtDecode(string file, int change)
    {
        List<byte[]> items = Items(HeaderParts(file).Body);
        AssertRefused(Definite(change < 0 ? items.Take(items.Count - 1) : [.. items, .. Enumerable.Repeat(items[^1], change)]));
    }

    [Fact]
    public void ElevenItemHeaderBodyReadsAsDijkstraWithNoAnnouncement()
    {
        // The ledger CDDL at 95b369053fd3 (dijkstra.cddl, header_body): Babbage's ten fields, a bool, then an announcement or nil, twelve items in all.
        // Eleven, which a node never writes, read as if the last were nil.
        byte[] body = Definite([.. Items(HeaderParts("preprod-conway.block.cbor").Body), [0xF4]]);
        BlockHeaderBody decoded = BlockHeaderBody.Read(body, out int consumed);
        DijkstraHeaderBody dijkstra = Assert.IsType<DijkstraHeaderBody>(decoded.Value);
        Assert.False(dijkstra.BodyContainsLeiosCertificate);
        Assert.Null(dijkstra.EndorserBlockAnnouncement);
        Assert.Equal(body.Length, consumed);
        Assert.Equal(body, decoded.Raw.ToArray());
    }

    [Theory]
    [InlineData("80")]
    [InlineData("8A")]
    [InlineData("8F")]
    [InlineData("A0")]
    [InlineData("")]
    public void NonHeaderBodyInputFailsAtDecode(string hex) => AssertRefused(Convert.FromHexString(hex));

    [Fact]
    public void FullLengthHeaderBodyCutShortFailsAtDecode() => AssertRefused(HeaderParts("preprod-conway.block.cbor").Body[..^1]);

    [Theory]
    [InlineData("shelley1.block", true)]
    [InlineData("preprod-conway.block.cbor", false)]
    public void IndefiniteHeaderBodyStillDecodes(string file, bool alonzo)
    {
        byte[] body = [0x9F, .. Items(HeaderParts(file).Body).SelectMany(item => item), 0xFF];
        BlockHeaderBody decoded = BlockHeaderBody.Read(body, out int consumed);
        Assert.IsType(alonzo ? typeof(AlonzoHeaderBody) : typeof(BabbageHeaderBody), decoded.Value);
        Assert.Equal(body.Length, consumed);
        Assert.True(IsIndefinite(decoded));
    }

    [Fact]
    public void FullLengthHeaderBodyIsReadByLengthAndBadFieldsFailWhenRead()
    {
        List<byte[]> items = Items(HeaderParts("preprod-conway.block.cbor").Body);
        ulong slot = new CborReader(items[1]).ReadUInt64();
        items[0] = Convert.FromHexString("6161");
        BabbageHeaderBody body = Assert.IsType<BabbageHeaderBody>(BlockHeaderBody.Read(Definite(items), out _).Value);
        Assert.Equal(slot, body.Slot);
        _ = Assert.Throws<CborDecodeException>(() => _ = body.BlockNumber);
    }

    private static bool IsIndefinite<T>(T value) where T : ICborType => value.IsIndefinite;

    private static void AssertRefused(byte[] data) =>
        Assert.StartsWith(Union, Assert.Throws<CborDecodeException>(() => BlockHeaderBody.Read(data, out _)).TypePath, StringComparison.Ordinal);

    private static string TestData(string name) => Path.Combine(AppContext.BaseDirectory, "TestData", name);

    internal static (byte[] Header, byte[] Body) HeaderParts(string file)
    {
        byte[] bytes = Path.GetExtension(file) == ".cbor"
            ? File.ReadAllBytes(TestData(file))
            : Convert.FromHexString(File.ReadAllText(TestData(file)).Trim());
        CborReader reader = new(bytes);
        reader.ReadBeginArray();
        _ = reader.ReadSize();
        if (reader.GetCurrentDataItemType() is not CborDataItemType.Array)
        {
            _ = reader.ReadUInt64();
            reader.ReadBeginArray();
            _ = reader.ReadSize();
        }
        byte[] header = reader.ReadDataItem().ToArray();
        CborReader parts = new(header);
        parts.ReadBeginArray();
        _ = parts.ReadSize();
        return (header, parts.ReadDataItem().ToArray());
    }

    private static List<byte[]> Items(byte[] body)
    {
        CborReader reader = new(body);
        reader.ReadBeginArray();
        int count = reader.ReadSize();
        List<byte[]> items = [];
        for (int i = 0; i < count; i++)
        {
            items.Add(reader.ReadDataItem().ToArray());
        }
        return items;
    }

    private static byte[] Definite(IEnumerable<byte[]> items)
    {
        List<byte[]> list = [.. items];
        return [(byte)(0x80 + list.Count), .. list.SelectMany(item => item)];
    }
}
