using System.Security.Cryptography;
using Chrysalis.Codec;
using Chrysalis.Codec.Serialization;
using Chrysalis.Codec.Types.Cardano.Core.Header;
using Chrysalis.Network.Cbor.ChainSync;
using Chrysalis.Network.Cbor.Common;
using Chrysalis.Network.Cbor.LocalStateQuery;
using SAIB.Cbor;
using Xunit;

namespace Chrysalis.Network.Tests;

public class ChainSyncHeaderTests
{
    // Synthetic structural fixtures, not ledger-valid blocks: variants 1–4 use
    // the Alonzo body layout, 5–6 Babbage; unknown variant 7 reuses the latter.
    // Slot 2 is deliberately overlong (1802);
    // definite/indefinite outer lists must retain their original bytes, not re-encode.
    // Expected digests: Python 3.12 hashlib.blake2b(bytes.fromhex(header), digest_size=32).
    // A trailing 00 documents today's accepted suffix behavior (phase-2 validation lead).
    [Theory]
    [InlineData(1, "828f011802f64040824040824040004040000040000040", "34b680037b42801aef3a6de89f29c8298a0cf9357e1e6f78541ec3f6d9867098", 23)]
    [InlineData(1, "828f011802f6404082404082404000404000004000004000", "34b680037b42801aef3a6de89f29c8298a0cf9357e1e6f78541ec3f6d9867098", 23)]
    [InlineData(1, "9f8f011802f64040824040824040004040000040000040ff", "02daa62b801afeb14c738f5775ac6c27bcde9676a7289694fba577e00e6634c8", 24)]
    [InlineData(1, "9f8f011802f64040824040824040004040000040000040ff00", "02daa62b801afeb14c738f5775ac6c27bcde9676a7289694fba577e00e6634c8", 24)]
    [InlineData(2, "828f011802f64040824040824040004040000040000040", "34b680037b42801aef3a6de89f29c8298a0cf9357e1e6f78541ec3f6d9867098", 23)]
    [InlineData(2, "828f011802f6404082404082404000404000004000004000", "34b680037b42801aef3a6de89f29c8298a0cf9357e1e6f78541ec3f6d9867098", 23)]
    [InlineData(2, "9f8f011802f64040824040824040004040000040000040ff", "02daa62b801afeb14c738f5775ac6c27bcde9676a7289694fba577e00e6634c8", 24)]
    [InlineData(2, "9f8f011802f64040824040824040004040000040000040ff00", "02daa62b801afeb14c738f5775ac6c27bcde9676a7289694fba577e00e6634c8", 24)]
    [InlineData(3, "828f011802f64040824040824040004040000040000040", "34b680037b42801aef3a6de89f29c8298a0cf9357e1e6f78541ec3f6d9867098", 23)]
    [InlineData(3, "828f011802f6404082404082404000404000004000004000", "34b680037b42801aef3a6de89f29c8298a0cf9357e1e6f78541ec3f6d9867098", 23)]
    [InlineData(3, "9f8f011802f64040824040824040004040000040000040ff", "02daa62b801afeb14c738f5775ac6c27bcde9676a7289694fba577e00e6634c8", 24)]
    [InlineData(3, "9f8f011802f64040824040824040004040000040000040ff00", "02daa62b801afeb14c738f5775ac6c27bcde9676a7289694fba577e00e6634c8", 24)]
    [InlineData(4, "828f011802f64040824040824040004040000040000040", "34b680037b42801aef3a6de89f29c8298a0cf9357e1e6f78541ec3f6d9867098", 23)]
    [InlineData(4, "828f011802f6404082404082404000404000004000004000", "34b680037b42801aef3a6de89f29c8298a0cf9357e1e6f78541ec3f6d9867098", 23)]
    [InlineData(4, "9f8f011802f64040824040824040004040000040000040ff", "02daa62b801afeb14c738f5775ac6c27bcde9676a7289694fba577e00e6634c8", 24)]
    [InlineData(4, "9f8f011802f64040824040824040004040000040000040ff00", "02daa62b801afeb14c738f5775ac6c27bcde9676a7289694fba577e00e6634c8", 24)]
    [InlineData(5, "828a011802f640408240400040844000004082000040", "7c720f268fd4956a938f70143b416ece2f2c0a5e63fff46b56033d95988aa09d", 22)]
    [InlineData(5, "828a011802f64040824040004084400000408200004000", "7c720f268fd4956a938f70143b416ece2f2c0a5e63fff46b56033d95988aa09d", 22)]
    [InlineData(5, "9f8a011802f640408240400040844000004082000040ff", "04d2fc5217c156cada82b3f259e9bac49ece9ef4b1c7771e69d15cce03218624", 23)]
    [InlineData(5, "9f8a011802f640408240400040844000004082000040ff00", "04d2fc5217c156cada82b3f259e9bac49ece9ef4b1c7771e69d15cce03218624", 23)]
    [InlineData(6, "828a011802f640408240400040844000004082000040", "7c720f268fd4956a938f70143b416ece2f2c0a5e63fff46b56033d95988aa09d", 22)]
    [InlineData(6, "828a011802f64040824040004084400000408200004000", "7c720f268fd4956a938f70143b416ece2f2c0a5e63fff46b56033d95988aa09d", 22)]
    [InlineData(6, "9f8a011802f640408240400040844000004082000040ff", "04d2fc5217c156cada82b3f259e9bac49ece9ef4b1c7771e69d15cce03218624", 23)]
    [InlineData(6, "9f8a011802f640408240400040844000004082000040ff00", "04d2fc5217c156cada82b3f259e9bac49ece9ef4b1c7771e69d15cce03218624", 23)]
    [InlineData(7, "828a011802f64040824040004084400000408200004000", "7c720f268fd4956a938f70143b416ece2f2c0a5e63fff46b56033d95988aa09d", 22)]
    public void ExtractPointHashesExactlyTheOriginalHeaderInEveryShelleyEra(int variant, string hex, string expectedHash, int headerLength)
    {
        byte[] bytes = Convert.FromHexString(hex);
        BlockHeader decoded = CborSerializer.Deserialize<BlockHeader>(bytes);
        Assert.Equal(headerLength, decoded.Raw.Length);
        Assert.Equal(bytes.AsSpan(0, headerLength).ToArray(), decoded.Raw.ToArray());
        Assert.Equal(expectedHash, decoded.Hash.ToString());
        ChainPoint point = new ChainSyncHeader(checked((byte)variant), null, bytes).ExtractPoint();
        Assert.Equal(2UL, point.Slot);
        Assert.Equal(1UL, point.BlockNumber);
        Assert.Equal(expectedHash, Convert.ToHexStringLower(point.Hash));
    }

    // Synthetic structural headers, not ledger-valid signed blocks. Independent
    // Python cbor2/hashlib goldens (including exact 8200/8201 hash prefixes and
    // decoded slot/height facts) were computed outside this repository; the digests below are those goldens.
    [Fact]
    public void ExtractPointPinsByronEbbAndMainAgainstIndependentDigests()
    {
        byte[] ebbHeader = Convert.FromHexString("85182a411141228203811903e780");
        ChainPoint ebb = new ChainSyncHeader(0, 0, ebbHeader).ExtractPoint();
        Assert.Equal(64800UL, ebb.Slot);
        Assert.Equal(0UL, ebb.BlockNumber);
        Assert.Equal("cec23e76b77bea5f33d1bf34f654c96ddbc0a85f5d1ef2353520a7abe4263fbc", Convert.ToHexStringLower(ebb.Hash));

        byte[] mainHeader = Convert.FromHexString("85182a41338483004040804040848204187b41448119ddd5820040848300000082647465737401a040");
        ChainPoint main = new ChainSyncHeader(0, 1, mainHeader).ExtractPoint();
        Assert.Equal(86523UL, main.Slot);
        Assert.Equal(56789UL, main.BlockNumber);
        Assert.Equal("90a62abc5aa2541ff647f3bea0923e7125c820a6e68d841a798ca913eabe8df9", Convert.ToHexStringLower(main.Hash));
    }

    // Provenance (Apache-2.0): ouroboros-consensus release-ouroboros-consensus-6.1.0.0 (ea09ca5b), ouroboros-consensus-cardano/golden/cardano/:
    // CardanoNodeToNodeVersion2/Header_Dijkstra, the header of a Dijkstra block as node-to-node chain sync sends it, [7, tag24(header)], with a
    // twelve-field header body; and QueryVersion3/CardanoNodeToClientVersion20/Result_Dijkstra_LedgerTip, the point of that block, [[9, hash]].
    // The ledger hashes this header as the header body's bytes followed by the KES signature's own bytes, not as the header's bytes.
    private const string DijkstraHeader = "8207d818590377828c03095820bb30a42c1e62f0afda5f0a4e8a562f7a13a24cea00ee81917b86b89e801314aa58208a88e3dd7409f195fd52db2d3cba5d72ca6709bf1d94121bf3748801b40f6f5c58208a88e3dd7409f195fd52db2d3cba5d72ca6709bf1d94121bf3748801b40f6f5c8258404fefc7c718693b57c87170ceba220382afbdd148c0a53b4a009ca63ad1f101483a6170c83a77f23d362a68dcb502802df7f98fa4f7a78b4082b211530e1234305850f770f6769ae9871d42b970fc6254bb927c2181fff45897f241bd72221d86d33c8df64c0a3c8cbb9aa52fef191d7202465c52df8d33727a38c7dc5d40864d753348a340f8afcbb3bb05d4a03f16b1080d19092958205329b24a7688be59aa7dff62bd44b81b92e220fbe6c3fe2616702b9b78bcd26e845820d298da3803eb9958f01c02e73f2410f2f9bb2ecbc346526b1b76772e1bdd7db500005840940f8a3696847e4a238705bdd27a345086282067b9bc5cb7b69847ca8756085844d576f59ab056c169a504320cc1eab4c11fd529482b3c57da6fa96d44635b08820200f48258205329b24a7688be59aa7dff62bd44b81b92e220fbe6c3fe2616702b9b78bcd26e187b5901c0d95b6cb1953df7a35ec00b38b6ffc8ac0d8eac75d4b799f4d6cd8deae62b4645216d10825035443882cbb7a49dae08b2f09f9bac9e9469f8e3ab32fcd719380fcc6a5ab5c9b40f817c715df558af7d07b6186f0ccf31715ec2fb00980730ac166af657e6670608afe1bf651d496e01b1c7ff1eb44614d8cfd1b7e32b2c2939349236cc0ada145d8d8d7ad919ef1e60c8bbad31dbedf9f395849705a00c14a8785106aae31f55abc5b1f2089cbef16d9401f158704c1e4f740f7125cfc700a99d97d0332eacb33e4bbc8dab2872ec2b3df9e113addaebd156bfc64fdfc732614d2aedd10a58a34993b7b08c822af3aa615b6bbb9b267bc902e4f1075e194aed084ca18f8bcde1a6b094bf3f5295a0d454c0a083ed5b74f7092fc0a7346c03979a30eeea76d686e512ba48d21544ba874886cdd166cbf275b11f1f3881f4c4277c09a24b88fc6168f4578267bdc9d62cb9b78b8dfc888ccce226a177725f39e7d50930552861d1e88b7898971c780dc3b773321ba1854422b5cecead7d50e77783050eeae2cd9595b9cd91681c72e5d53bb7d12f28dec9b2847ee70a3d7781fb1133aea3b169f536ff5945ec0a76950e51beded0627bb78120617a2f0842e50e39";
    private const string DijkstraLedgerTip = "818209582026f6f07395f03187bc2c4814c74285c22f9ab19ae2a11ce4f0e710b614ca3f2c";

    [Fact]
    public void ExtractPointHashesADijkstraHeaderAsTheLedgerDoes()
    {
        byte[] payload = Convert.FromHexString(DijkstraHeader);
        byte[] answer = Convert.FromHexString(DijkstraLedgerTip);
        Assert.Equal("710586b01b90821540e8637718672c8b5f188a2aa57a0f9ae53fde3fa71dbafa", Convert.ToHexStringLower(SHA256.HashData(payload)));
        Assert.Equal("1163d8f7928641980fe06ddf87493b11f0f17719e232c83e7844c9a784860200", Convert.ToHexStringLower(SHA256.HashData(answer)));
        SpecificPoint tip = Assert.IsType<SpecificPoint>(CborSerializer.Deserialize<LedgerTipResponse>(answer).Point);
        ChainSyncHeader header = ChainSyncHeader.Decode(payload);
        Assert.Equal("Dijkstra", header.Era);
        ChainPoint point = header.ExtractPoint();
        Assert.Equal((9UL, 9UL, 3UL), (tip.Slot, point.Slot, point.BlockNumber));
        Assert.Equal(tip.Hash.ToArray(), point.Hash);
        BlockHeader decoded = CborSerializer.Deserialize<BlockHeader>(header.HeaderCbor);
        Assert.Equal(tip.Hash, decoded.Hash);
        DijkstraHeaderBody body = Assert.IsType<DijkstraHeaderBody>(decoded.HeaderBody.Value);
        Assert.False(body.BodyContainsLeiosCertificate);
        EndorserBlockAnnouncement announcement = body.EndorserBlockAnnouncement!.Value;
        Assert.Equal(("5329b24a7688be59aa7dff62bd44b81b92e220fbe6c3fe2616702b9b78bcd26e", 123UL), (announcement.Hash.ToString(), announcement.Size));
    }

    [Theory]
    [InlineData(6, null, "", 3)]
    [InlineData(6, null, "d818", 3)]
    [InlineData(6, null, "c7d818", 3)]
    [InlineData(6, null, "d818", 0)]
    [InlineData(6, null, "d818", 24)]
    [InlineData(6, null, "d818", 256)]
    [InlineData(1, null, "d818", 256)]
    [InlineData(2, null, "d818", 256)]
    [InlineData(3, null, "d818", 256)]
    [InlineData(4, null, "d818", 256)]
    [InlineData(5, null, "d818", 256)]
    [InlineData(0, 0, "", 3)]
    [InlineData(0, 1, "d818", 3)]
    [InlineData(0, 1, "c2d818", 3)]
    [InlineData(0, 0, "d818", 0)]
    [InlineData(0, 1, "d818", 24)]
    [InlineData(0, 1, "d818", 256)]
    public void DecodeBorrowsExactSliceForDefiniteHeaders(int variant, int? byronSubTag, string tagHex, int length)
    {
        byte expectedVariant = checked((byte)variant);
        byte? expectedSubTag = byronSubTag is int sub ? checked((byte)sub) : null;
        byte[] prefix = HeaderPrefix(expectedVariant, expectedSubTag);
        byte[] tag = Convert.FromHexString(tagHex);
        byte[] size = length < 24 ? [(byte)(0x40 + length)] : length <= 0xFF ? [0x58, (byte)length] : [0x59, (byte)(length >> 8), (byte)length];
        byte[] body = [.. Enumerable.Range(0, length).Select(static i => (byte)((i * 31) + 7))];
        byte[] backing = [0xEE, 0xDD, 0xCC, .. prefix, .. tag, .. size, .. body, 0xFE, 0xED];
        ReadOnlyMemory<byte> payload = backing.AsMemory(3);
        int expectedStart = prefix.Length + tag.Length + size.Length;

        ChainSyncHeader decoded = ChainSyncHeader.Decode(payload);
        Assert.Equal(expectedVariant, decoded.Variant);
        Assert.Equal(expectedSubTag, decoded.ByronSubTag);
        Assert.Equal(body, decoded.HeaderCbor.ToArray());
        Assert.True(decoded.HeaderCbor.Equals(payload.Slice(expectedStart, length)));
    }

    [Theory]
    [InlineData(6, null, "d818", "5f4042a1b24043c3d4e541f6ff", "a1b2c3d4e5f6")]
    [InlineData(6, null, "", "5f43010203ff", "010203")]
    [InlineData(0, 1, "c2d818", "5f4041aa4043bbccddff", "aabbccdd")]
    [InlineData(0, 0, "d818", "5f40ff", "")]
    public void DecodeOwnsJoinedCopyForIndefiniteChunkedHeaders(int variant, int? byronSubTag, string tagHex, string chunksHex, string expectedHex)
    {
        byte expectedVariant = checked((byte)variant);
        byte? expectedSubTag = byronSubTag is int sub ? checked((byte)sub) : null;
        byte[] backing = [0xEE, 0xDD, 0xCC, .. HeaderPrefix(expectedVariant, expectedSubTag), .. Convert.FromHexString(tagHex + chunksHex), 0xFE, 0xED];
        byte[] expected = Convert.FromHexString(expectedHex);

        ChainSyncHeader decoded = ChainSyncHeader.Decode(backing.AsMemory(3));
        Assert.Equal(expectedVariant, decoded.Variant);
        Assert.Equal(expectedSubTag, decoded.ByronSubTag);
        Assert.Equal(expected, decoded.HeaderCbor.ToArray());
        backing.AsSpan().Fill(0x55);
        Assert.Equal(expected, decoded.HeaderCbor.ToArray());
    }

    [Theory]
    [InlineData("8206d8185f41016161ff")]
    [InlineData("820082820100d8185f41016161ff")]
    [InlineData("82065f5f4101ffff")]
    [InlineData("8206d8185f4101")]
    [InlineData("820082820100d8185f4101")]
    [InlineData("8206d81858")]
    [InlineData("8200828201005901")]
    [InlineData("8206d818440102")]
    [InlineData("8200828201005f430102")]
    [InlineData("8206d8")]
    [InlineData("820082820100d818d8")]
    [InlineData("8206d818d818d8184101")]
    [InlineData("820082820100d818d818d8184101")]
    public void DecodeRejectsMalformedHeadersWithCborException(string hex)
    {
        byte[] wire = Convert.FromHexString(hex);
        byte[] backing = [0xEE, 0xDD, .. wire];
        _ = Assert.Throws<CborException>(() => ChainSyncHeader.Decode(backing.AsMemory(2, wire.Length)));
    }

    private static byte[] HeaderPrefix(byte variant, byte? byronSubTag) =>
        variant == 0 ? [0x82, 0x00, 0x82, 0x82, byronSubTag!.Value, 0x07] : [0x82, variant];
}
